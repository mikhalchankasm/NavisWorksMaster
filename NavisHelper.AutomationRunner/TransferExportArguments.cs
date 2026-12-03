using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace NavisHelper.AutomationRunner
{
    public sealed class TransferExportArguments
    {
        public const string CommandName = "transfer-export";
        public const string PluginId = "NavisHelper.TransferExport.CBC";
        private static readonly Regex JobPattern = new Regex(@"\ALocal\\NavisHelper-Transfer-[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

        public string NavisworksDirectory { get; set; }
        public string SourcePath { get; set; }
        public string RequestPath { get; set; }
        public string OutputPath { get; set; }
        public bool Overwrite { get; set; }
        public string JobName { get; set; }

        public static TransferExportArguments Parse(string[] args, out string error)
        {
            error = null;
            if (args == null || args.Length == 0 || !string.Equals(args[0], CommandName, StringComparison.Ordinal))
                return Fail("Expected the transfer-export command.", out error);

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var overwrite = false;
            for (int i = 1; i < args.Length; i++)
            {
                string option = args[i];
                if (option == "--overwrite")
                {
                    if (overwrite)
                        return Fail("Repeated option: --overwrite", out error);
                    overwrite = true;
                    continue;
                }
                if (option != "--navisworks-dir" && option != "--source" && option != "--request" &&
                    option != "--output" && option != "--job")
                    return Fail("Unknown option: " + option, out error);
                if (values.ContainsKey(option))
                    return Fail("Repeated option: " + option, out error);
                if (++i >= args.Length || string.IsNullOrEmpty(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    return Fail("Missing value for " + option, out error);
                values.Add(option, args[i]);
            }

            foreach (string option in new[] { "--navisworks-dir", "--source", "--request", "--output" })
                if (!values.ContainsKey(option))
                    return Fail("Missing required option " + option, out error);

            foreach (string option in new[] { "--navisworks-dir", "--source", "--request", "--output" })
                if (!DatasmithExportArguments.IsAbsolute(values[option]))
                    return Fail(option + " must be an absolute drive or UNC path.", out error);

            string sourceExt = Path.GetExtension(values["--source"]);
            if (!string.Equals(sourceExt, ".nwd", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(sourceExt, ".nwf", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(sourceExt, ".nwc", StringComparison.OrdinalIgnoreCase))
                return Fail("--source must have extension .nwd, .nwf or .nwc.", out error);

            if (!string.Equals(Path.GetExtension(values["--request"]), ".json", StringComparison.OrdinalIgnoreCase))
                return Fail("--request must have extension .json.", out error);
            if (!string.Equals(Path.GetExtension(values["--output"]), ".json", StringComparison.OrdinalIgnoreCase))
                return Fail("--output must have extension .json.", out error);

            string job;
            values.TryGetValue("--job", out job);
            if (job != null && !JobPattern.IsMatch(job))
                return Fail("--job must be a server transfer job name.", out error);

            return new TransferExportArguments
            {
                NavisworksDirectory = values["--navisworks-dir"],
                SourcePath = values["--source"],
                RequestPath = values["--request"],
                OutputPath = values["--output"],
                Overwrite = overwrite,
                JobName = job,
            };
        }

        public string[] ToPluginParameters() => Overwrite
            ? new[] { RequestPath, OutputPath, "overwrite" }
            : new[] { RequestPath, OutputPath };

        public string[] ToCommandLine()
        {
            var args = new List<string>
            {
                CommandName,
                "--navisworks-dir", NavisworksDirectory,
                "--source", SourcePath,
                "--request", RequestPath,
                "--output", OutputPath,
            };
            if (Overwrite)
                args.Add("--overwrite");
            if (JobName != null)
                args.AddRange(new[] { "--job", JobName });
            return args.ToArray();
        }

        private static TransferExportArguments Fail(string message, out string error)
        {
            error = message;
            return null;
        }
    }
}
