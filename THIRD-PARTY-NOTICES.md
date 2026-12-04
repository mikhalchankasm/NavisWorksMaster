# Third-Party Notices

NavisHelper distributions include the components below. Full upstream license
and notice texts are shipped in the `licenses/` directory.

| Component and shipped version | License | Full text | Official upstream |
|---|---|---|---|
| Newtonsoft.Json 13.0.3 | MIT | `licenses/Newtonsoft.Json-13.0.3-LICENSE.md` | https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.3 |
| Tomlyn 2.10.1 | BSD-2-Clause | `licenses/Tomlyn-2.10.1-LICENSE.txt` | https://github.com/xoofx/Tomlyn/tree/2.10.1 |
| System.ValueTuple 4.5.0 | MIT | `licenses/System.ValueTuple-4.5.0-LICENSE.TXT`; `licenses/System.ValueTuple-4.5.0-THIRD-PARTY-NOTICES.TXT` | https://www.nuget.org/packages/System.ValueTuple/4.5.0 |
| ModelContextProtocol 2.2.0; ModelContextProtocol.Core 2.2.0 | Apache-2.0 | `licenses/ModelContextProtocol-2.2.0-LICENSE`; `licenses/ModelContextProtocol-2.2.0-THIRD-PARTY-NOTICES.txt` | https://github.com/modelcontextprotocol/csharp-sdk/tree/v2.2.0 |
| Microsoft.Extensions.AI.Abstractions 10.8.3 | MIT | `licenses/dotnet-extensions-10.8.3-LICENSE`; `licenses/dotnet-extensions-10.8.3-THIRD-PARTY-NOTICES.TXT` | https://github.com/dotnet/extensions/tree/v10.8.3 |
| Microsoft.Extensions.Caching.Abstractions 10.0.10; Microsoft.Extensions.Configuration, Configuration.Abstractions, Configuration.Binder, Configuration.CommandLine, Configuration.EnvironmentVariables, Configuration.FileExtensions, Configuration.Json, Configuration.UserSecrets, DependencyInjection, DependencyInjection.Abstractions, Diagnostics, Diagnostics.Abstractions, FileProviders.Abstractions, FileProviders.Physical, FileSystemGlobbing, Hosting, Hosting.Abstractions, Logging, Logging.Abstractions, Logging.Configuration, Logging.Console, Logging.Debug, Logging.EventLog, Logging.EventSource, Options, Options.ConfigurationExtensions, Primitives 10.0.15; System.Diagnostics.EventLog 10.0.15 | MIT | `licenses/dotnet-runtime-10.0.15-LICENSE.TXT`; `licenses/dotnet-runtime-10.0.15-THIRD-PARTY-NOTICES.TXT` | https://github.com/dotnet/runtime/tree/v10.0.10; https://github.com/dotnet/runtime/tree/v10.0.15 |
| Microsoft.NETCore.App.Runtime.win-x64 10.0.15, used by the self-contained MCP configurator and generated .NET apphosts | MIT, with `coreclr.dll` and `Microsoft.DiaSymReader.Native.amd64.dll` governed by the Microsoft .NET Library License on Windows | `licenses/dotnet-runtime-10.0.15-LICENSE.TXT`; `licenses/dotnet-runtime-10.0.15-THIRD-PARTY-NOTICES.TXT`; `licenses/Microsoft-DotNet-Library-License.html` | https://github.com/dotnet/runtime/tree/v10.0.15; https://github.com/dotnet/core/blob/v10.0.15/license-information-windows.md |

Autodesk Navisworks API assemblies are build-time and host-provided
dependencies. They are not included in the NavisHelper distribution.
