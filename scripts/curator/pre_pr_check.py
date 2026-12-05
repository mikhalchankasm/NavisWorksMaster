"""Read-only checks on a branch/worktree base-to-working-tree diff before a PR."""

import argparse
import difflib
import os
from pathlib import Path
import re
import subprocess
import tempfile

from scripts.check_mcp_command_catalog import pascal_to_snake
from scripts.check_source_sizes import (
    CS_LINE_BREAK_RE,
    CS_LINE_LIMIT,
    decode_cs_bytes,
    is_checked_cs_path,
    read_cs_text,
)

GIT_TIMEOUT = 300
# AGENTS.md section 3: a new MCP tool's guard-required edits (tool counts, catalog,
# baseline, capability table, count asserts) do not count toward the 10 files. A guard
# file is exempt only when it changes counts and adds or rewrites lines naming a new tool.
_NUMBER = re.compile(r'\d[\d,.]*')
_MCP_TOOL_ATTRIBUTE = re.compile(r'\[McpServerTool\b')
_MCP_TOOL_METHOD = re.compile(r'\bpublic\s+(?:async\s+)?[\w<>,\[\]\.\s]+\s+(?P<name>[A-Z]\w*)\s*\(')
GUARD_REQUIRED_TOOL_FILES = frozenset({
    # documented tool counts and tool rows, checked by scripts/check_mcp_command_catalog.py
    'README.md',
    'README.ru.md',
    'docs/MCP_CLIENT_GUIDE.md',
    'docs/reference/README_FULL.md',
    'docs/reference/README_FULL.ru.md',
    # catalog, baseline and capability table
    'docs/NAVISWORKS_MCP_COMMAND_CATALOG.md',
    'docs/MCP_TOOL_BASELINE.md',
    'docs/MCP_TOOL_CONTRACTS.md',
    # tool-count asserts
    'NavisHelper.McpServer.Tests/McpCatalogResourceTests.cs',
    'NavisHelper.McpServer.Tests/McpReadOnlyModeTests.cs',
    'NavisHelper.McpServer.Tests/McpToolAnnotationsTests.cs',
    'NavisHelper.McpServer.Tests/ToolCapabilitiesTests.cs',
})
# The full L0 suite takes minutes; an hour only stops a hung test host.
L0_TIMEOUT = 3600

_CS_TOKENS = re.compile(
    r'//[^\r\n]*|/\*.*?\*/|'
    r'(?P<raw_quotes>"{3,})(?P<raw_text>.*?)(?P=raw_quotes)|'
    r'@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'
    r"'(?:\\.|[^'\\])*'|[A-Za-z_]\w*|\S",
    re.DOTALL,
)
_CS_ESCAPE = re.compile(r"\\(u[0-9a-fA-F]{4}|U[0-9a-fA-F]{8}|x[0-9a-fA-F]{1,4}|.)")
_ESCAPES = dict(zip('abfnrtv0', '\a\b\f\n\r\t\v\0'))


def _unescape(match):
    value = match[1]
    if value[0] in 'uUx' and len(value) > 1:
        return chr(int(value[1:], 16))
    return _ESCAPES.get(value, value)


def _literal(token):
    text, raw_text = token
    if raw_text is not None:
        return raw_text
    if text.startswith('@"'):
        return text[2:-1].replace('""', '"')
    if text.startswith('"'):
        return _CS_ESCAPE.sub(_unescape, text[1:-1])
    return None


def _description_literals(source):
    tokens = [
        (match[0], match['raw_text'])
        for match in _CS_TOKENS.finditer(source)
        if not match[0].startswith(('//', '/*'))
    ]
    literals = []
    for index, (token, _) in enumerate(tokens):
        if token != 'Description' or index + 1 >= len(tokens):
            continue
        if tokens[index + 1][0] != '(':
            continue
        cursor = index + 2
        parts = []
        while cursor < len(tokens):
            value = _literal(tokens[cursor])
            if value is None:
                break
            parts.append(value)
            cursor += 1
            if cursor < len(tokens) and tokens[cursor][0] == '+':
                cursor += 1
                continue
            if cursor < len(tokens) and tokens[cursor][0] == ')':
                literals.append(''.join(parts))
            break
    return literals


class GitError(RuntimeError):
    pass


def _git(worktree, *args, allowed=(0,), input=None):
    try:
        result = subprocess.run(
            ['git', '--no-optional-locks', *args], cwd=worktree,
            capture_output=True, encoding='utf-8', errors='surrogateescape', input=input,
            timeout=GIT_TIMEOUT,
        )
    except subprocess.TimeoutExpired as error:
        raise GitError(f'git {args[0] if args else ""} timed out after {GIT_TIMEOUT}s') from error
    if result.returncode not in allowed:
        raise GitError(result.stderr.strip() or f'git exited {result.returncode}')
    return result


def _run_with_deadline(command, cwd, timeout):
    """Run command with stdout and stderr in a temp file; return (exit code or None on timeout, output).

    Not pipes: a descendant that inherits a pipe and outlives the killed command (a test host)
    would keep subprocess.run waiting for EOF after the deadline on Windows.
    """
    with tempfile.TemporaryFile() as log:
        try:
            code = subprocess.run(command, cwd=cwd, stdout=log, stderr=subprocess.STDOUT, timeout=timeout).returncode
        except subprocess.TimeoutExpired:
            code = None
        log.seek(0)
        return code, log.read().decode('utf-8', errors='replace')


def _numstat(output):
    entries = []
    records = iter(output.split('\0'))
    for record in records:
        if record:
            added, removed, path = record.split('\t', 2)
            if not path:
                next(records)
                path = next(records)
            lines = sum(int(value) for value in (added, removed) if value != '-')
            entries.append((path, lines))
    return entries


def _check_whitespace(worktree, args):
    result = _git(worktree, *args, allowed=(0, 1, 2, 3))
    if result.stdout:
        print(result.stdout.rstrip())
    return bool(result.stdout) or result.returncode in (2, 3)


def _overlong_changed_lines(old_text, new_text, limit=CS_LINE_LIMIT):
    """Return `(line_no, length)` for added or modified lines exceeding `limit`."""
    new_lines = CS_LINE_BREAK_RE.split(new_text)
    if old_text is None:
        return [(i, len(line)) for i, line in enumerate(new_lines, 1) if len(line) > limit]
    old_lines = CS_LINE_BREAK_RE.split(old_text)
    violations = []
    for tag, _, _, j1, j2 in difflib.SequenceMatcher(None, old_lines, new_lines, autojunk=False).get_opcodes():
        if tag in ('insert', 'replace'):
            for idx in range(j1, j2):
                if len(new_lines[idx]) > limit:
                    violations.append((idx + 1, len(new_lines[idx])))
    return violations


def _check_cs_line_lengths(worktree, base_sha, changed_paths, tracked_paths, findings):
    """Enforce CS_LINE_LIMIT on added/modified C# lines, including lines edited in allowlisted files.

    Untouched pre-existing lines in `scripts/csharp_line_length_allowlist.txt` are ignored because
    only inserted/replaced diff lines are checked; any line actively edited in a PR must wrap.
    """
    for path in sorted(changed_paths):
        if not is_checked_cs_path(path):
            continue
        current_path = worktree / path
        if not current_path.is_file():
            continue
        old_text = None
        if path in tracked_paths:
            exists = _git(worktree, 'cat-file', '-e', f'{base_sha}:{path}', allowed=(0, 128))
            if exists.returncode == 0:
                try:
                    raw = subprocess.run(
                        ['git', '--no-optional-locks', 'show', f'{base_sha}:{path}'],
                        cwd=worktree, capture_output=True, timeout=GIT_TIMEOUT,
                    )
                except subprocess.TimeoutExpired as error:
                    raise GitError(f'git show {path} timed out after {GIT_TIMEOUT}s') from error
                if raw.returncode != 0:
                    raise GitError(raw.stderr.decode('utf-8', errors='replace').strip() or f'git show {path} failed')
                old_text = decode_cs_bytes(raw.stdout)
        violations = _overlong_changed_lines(old_text, read_cs_text(current_path))
        for line_no, length in violations:
            print(
                f'CS_LINE_TOO_LONG {path}:{line_no} ({length} > {CS_LINE_LIMIT}; '
                'wrap added/edited lines and ratchet scripts/csharp_line_length_allowlist.txt if listed)'
            )
        if violations:
            findings.append(f'CS_LINE_TOO_LONG {path}')


def _size_changes(worktree, base_sha, options, changed, untracked):
    records = iter(_git(worktree, 'diff', *options, '--raw', '--no-abbrev',
                        '--diff-filter=AD', '-z', base_sha, '--').stdout.split('\0'))
    deleted, added = {}, list(filter(None, untracked.split('\0')))
    for record in records:
        if not record:
            continue
        old_mode, new_mode, old_blob, _, status = record.split()
        path = next(records)
        if status == 'D' and old_mode != ':160000':
            deleted.setdefault(old_blob, []).append(path)
        elif status == 'A' and new_mode != '160000':
            added.append(path)
    counts = changed.copy()
    for path in added:
        if not deleted:
            break
        current_path = worktree / path
        if current_path.is_symlink():
            blob = _git(worktree, 'hash-object', '--stdin',
                        input=os.readlink(current_path)).stdout.strip()
        else:
            blob = _git(worktree, 'hash-object', '--', path).stdout.strip()
        matches = deleted.get(blob)
        if matches:
            counts.pop(matches.pop())
            counts[path] = 0
            if not matches:
                del deleted[blob]
    return counts


def _mcp_tool_names(source):
    """Method names of the `[McpServerTool]` methods in one C# source, as the catalog check finds them."""
    # Commented-out declarations register nothing.
    lines = [line for line in source.splitlines() if not line.lstrip().startswith('//')]
    names = set()
    for index, line in enumerate(lines):
        if not _MCP_TOOL_ATTRIBUTE.search(line):
            continue
        for lookahead in lines[index + 1:index + 30]:
            match = _MCP_TOOL_METHOD.search(lookahead)
            if match:
                names.add(match['name'])
                break
    return names


def _new_mcp_tools(worktree, base_sha, changed, tracked_paths):
    """Tool method names the changed MCP server sources register that the base did not."""
    before, after = set(), set()
    for path in changed:
        if not (path.startswith('NavisHelper.McpServer/') and path.endswith('.cs')):
            continue
        if path in tracked_paths:
            exists = _git(worktree, 'cat-file', '-e', f'{base_sha}:{path}', allowed=(0, 128))
            if exists.returncode == 0:
                before |= _mcp_tool_names(_git(worktree, 'show', f'{base_sha}:{path}').stdout)
        current_path = worktree / path
        if current_path.is_file():
            after |= _mcp_tool_names(current_path.read_text(encoding='utf-8-sig'))
    return after - before


def _count_change(old, new):
    """A rewritten line whose numbers changed and whose words barely did (a plural ending may follow the count)."""
    masked_old, masked_new = _NUMBER.sub('#', old), _NUMBER.sub('#', new)
    return (_NUMBER.findall(old) != _NUMBER.findall(new)
            and difflib.SequenceMatcher(None, masked_old, masked_new).ratio() >= 0.9)


def _guard_only_edit(diff, new_tools):
    """True when each hunk of a guard file only changes counts and adds or rewrites lines naming a new tool."""
    names = set(new_tools) | {pascal_to_snake(name) for name in new_tools}
    hunks = []
    for line in diff.splitlines():
        if line.startswith('@@'):
            hunks.append(([], []))
        elif hunks and line[:1] in '+-' and line[1:].strip():
            hunks[-1][line[0] == '+'].append(line[1:])
    for removed, added in hunks:
        rewrites = 0
        for new in added:
            if any(name in new for name in names):
                rewrites += 1
                continue
            old = next((old for old in removed if _count_change(old, new)), None)
            if old is None:
                return False
            removed.remove(old)
        # A removed line no count change took is only allowed as a line rewritten to name a new tool.
        if len(removed) > rewrites:
            return False
    return True


def _counted_files(size_changes, new_tools, file_diff):
    """Files that count toward the limit, and the guard-required edits a new tool exempts.

    `new_tools` is called only when a guard file changed, so other diffs skip the source scan."""
    guard = sorted(GUARD_REQUIRED_TOOL_FILES.intersection(size_changes))
    tools = new_tools() if guard else set()
    exempt = [path for path in guard if tools and _guard_only_edit(file_diff(path), tools)]
    return len(size_changes) - len(exempt), exempt


def _static_checks(worktree, base, findings, size_exception=None, new_code=False):
    base_tip = _git(worktree, 'rev-parse', '--verify', '--end-of-options',
                    base + '^{commit}').stdout.strip()
    base_sha = _git(worktree, 'merge-base', base_tip, 'HEAD').stdout.strip()
    options = ['--no-ext-diff', '--no-textconv', '--no-renames']
    tracked = _numstat(_git(worktree, 'diff', *options, '--numstat', '-z',
                            base_sha, '--').stdout)
    if _check_whitespace(worktree, ['diff', *options, '--check', base_sha, '--']):
        findings.append('DIFF_CHECK')

    untracked_result = _git(worktree, 'ls-files', '--others', '--exclude-standard', '-z')
    if untracked_result.stderr:
        raise GitError(untracked_result.stderr.strip())
    untracked = untracked_result.stdout
    changed = dict(tracked)
    for path in filter(None, untracked.split('\0')):
        args = ['diff', '--no-index', *options]
        stats = _numstat(_git(worktree, *args, '--numstat', '-z', '--',
                              os.devnull, path, allowed=(0, 1)).stdout)
        changed[path] = sum(lines for _, lines in stats)
        if _check_whitespace(worktree, [*args, '--check', '--', os.devnull, path]):
            if 'DIFF_CHECK' not in findings:
                findings.append('DIFF_CHECK')

    size_changes = _size_changes(worktree, base_sha, options, changed, untracked)
    lines = sum(size_changes.values())
    tracked_paths = {path for path, _ in tracked}
    files = len(size_changes)
    if size_exception:
        max_files, max_lines = 20, 900
        print(f'SIZE_EXCEPTION {size_exception}')
    elif new_code:
        max_files, max_lines = 5, 800
    else:
        max_files, max_lines = 10, 400
        files, exempt = _counted_files(
            size_changes, lambda: _new_mcp_tools(worktree, base_sha, changed, tracked_paths),
            lambda path: _git(worktree, 'diff', *options, '-U0', base_sha, '--', path).stdout)
        if exempt:
            print('GUARD_EDITS_EXEMPT ' + ' '.join(exempt))
    if files > max_files or lines > max_lines:
        findings.append(f'DIFF_TOO_LARGE {files} files {lines} lines')

    _check_cs_line_lengths(worktree, base_sha, changed, tracked_paths, findings)
    before, after = [], []
    for path in sorted(changed):
        if not (path.startswith('NavisHelper.McpServer/') and path.endswith('.cs')):
            continue
        if path in tracked_paths:
            exists = _git(worktree, 'cat-file', '-e', f'{base_sha}:{path}', allowed=(0, 128))
            if exists.returncode == 0:
                before += [(path, text) for text in
                           _description_literals(_git(worktree, 'show', f'{base_sha}:{path}').stdout)]
        current_path = worktree / path
        if current_path.exists():
            after += _description_literals(current_path.read_text(encoding='utf-8-sig'))
    words = lambda text: {word for word in re.findall(r'\w+', text.casefold())
                          if not word.isdigit()}
    after_words = [words(text) for text in after]
    for path in sorted({path for path, text in before
                        if not any(words(text) <= kept for kept in after_words)}):
        findings.append(f'DESCRIPTION_SHRUNK {path}')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--worktree', required=True, type=Path)
    parser.add_argument('--base', default='origin/main')
    parser.add_argument('--static-only', action='store_true')
    parser.add_argument('--new-code', action='store_true',
                        help='AGENTS.md section 3 new self-contained code limit (800 lines / 5 files)')
    parser.add_argument('--size-exception', metavar='REASON',
                        help='state reason for allowing up to 900 lines / 20 files')
    parser.add_argument('--allow-description-removal', metavar='REASON',
                        help='owner-approved description removal with the stated reason')
    args = parser.parse_args(argv)
    if args.size_exception is not None and not args.size_exception.strip():
        parser.error('--size-exception needs the reason that goes into the PR')
    if args.allow_description_removal is not None and not args.allow_description_removal.strip():
        parser.error('--allow-description-removal needs the owner-approved reason')
    findings = []
    try:
        _static_checks(args.worktree.resolve(), args.base, findings, args.size_exception, args.new_code)
    except (GitError, OSError, ValueError) as error:
        findings.append(f'STATIC_FAILED {error}')

    if args.allow_description_removal is not None:
        print(f'DESCRIPTION_REMOVAL_ALLOWED {args.allow_description_removal}')
        findings = [item for item in findings if not item.startswith('DESCRIPTION_SHRUNK ')]

    if not args.static_only:
        try:
            code, output = _run_with_deadline(
                ['dotnet', 'test', 'NavisHelper.McpServer.Tests/NavisHelper.McpServer.Tests.csproj', '-c', 'Release', '-m:1'],
                args.worktree, L0_TIMEOUT,
            )
            if output:
                print(output.rstrip())
            if code is None:
                findings.append(f'L0_FAILED dotnet test timed out after {L0_TIMEOUT}s')
            elif code:
                findings.append('L0_FAILED')
        except OSError as error:
            findings.append(f'L0_FAILED {error}')

    print('NOT_READY ' + ' '.join(' '.join(item.split()) for item in findings)
          if findings else 'READY')
    return 1 if findings else 0


if __name__ == '__main__':
    raise SystemExit(main())
