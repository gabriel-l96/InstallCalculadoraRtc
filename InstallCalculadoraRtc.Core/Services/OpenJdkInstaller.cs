using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Infrastructure;
using InstallCalculadoraRtc.Core.Logging;

namespace InstallCalculadoraRtc.Core.Services
{
    public class OpenJdkInstaller
    {
        private readonly ILogger _logger;

        public OpenJdkInstaller(ILogger logger)
        {
            _logger = logger;
        }

        public string ResolveExistingJavaHome(RtcConfig config)
        {
            string[] candidates = new string[]
            {
                config.JavaHome,
                Environment.GetEnvironmentVariable("JAVA_HOME"),
                FindJdkSubdirectory(Path.Combine(config.BaseInstallDirectory, "jdk"))
            };

            foreach (string candidate in candidates)
            {
                if (IsValidJdk(candidate, config.OpenJdkVersion))
                {
                    return candidate;
                }
            }

            return null;
        }

        public async Task<string> EnsureInstalledAsync(RtcConfig config)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            string existing = ResolveExistingJavaHome(config);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                _logger.Info("OpenJDK compativel ja encontrado em: " + existing);
                config.JavaHome = existing;
                TrySetJavaHomeEnvironmentVariable(existing);
                return existing;
            }

            string jdkRoot = Path.Combine(config.BaseInstallDirectory, "jdk");
            Directory.CreateDirectory(jdkRoot);

            string tempZip = Path.Combine(Path.GetTempPath(), string.Format("openjdk-{0}-{1}.zip", config.OpenJdkVersion, Guid.NewGuid().ToString("N")));
            _logger.Info(string.Format("Baixando OpenJDK {0} de {1}...", config.OpenJdkVersion, config.OpenJdkDownloadUrl));

            try
            {
                using (HttpClientHandler handler = new HttpClientHandler { AllowAutoRedirect = true })
                using (HttpClient client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromMinutes(15);
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("InstallCalculadoraRtc/1.0");

                    using (HttpResponseMessage response = await client.GetAsync(config.OpenJdkDownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        long? totalBytes = response.Content.Headers.ContentLength;

                        using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (FileStream output = File.Create(tempZip))
                        {
                            byte[] buffer = new byte[81920];
                            long totalRead = 0;
                            int lastReportedPercent = -1;
                            int bytesRead;

                            while ((bytesRead = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                            {
                                await output.WriteAsync(buffer, 0, bytesRead).ConfigureAwait(false);
                                totalRead += bytesRead;

                                if (totalBytes.HasValue && totalBytes.Value > 0)
                                {
                                    int percent = (int)((totalRead * 100L) / totalBytes.Value);
                                    if (percent / 10 > lastReportedPercent / 10)
                                    {
                                        lastReportedPercent = percent;
                                        _logger.Info(string.Format("Download OpenJDK {0}: {1}% ({2:F1} MB)", config.OpenJdkVersion, percent, totalRead / (1024.0 * 1024.0)));
                                    }
                                }
                            }
                        }
                    }
                }

                _logger.Info("Extraindo OpenJDK para " + jdkRoot + "...");
                CleanDirectoryContents(jdkRoot);
                ZipFile.ExtractToDirectory(tempZip, jdkRoot);

                string resolvedHome = FindJdkSubdirectory(jdkRoot);
                if (string.IsNullOrWhiteSpace(resolvedHome) || !IsValidJdk(resolvedHome, config.OpenJdkVersion))
                {
                    throw new InvalidOperationException("OpenJDK extraido, mas nao foi possivel validar bin\\java.exe na versao " + config.OpenJdkVersion + ".");
                }

                config.JavaHome = resolvedHome;
                TrySetJavaHomeEnvironmentVariable(resolvedHome);
                _logger.Info("OpenJDK instalado com sucesso em: " + resolvedHome);
                return resolvedHome;
            }
            finally
            {
                if (File.Exists(tempZip))
                {
                    try
                    {
                        File.Delete(tempZip);
                    }
                    catch
                    {
                    }
                }
            }
        }

        public bool IsValidJdk(string javaHome, int minMajorVersion)
        {
            if (string.IsNullOrWhiteSpace(javaHome))
            {
                return false;
            }

            string javaExe = Path.Combine(javaHome, "bin", "java.exe");
            if (!File.Exists(javaExe))
            {
                return false;
            }

            try
            {
                ProcessResult result = ProcessRunner.Run(javaExe, "-version", timeoutMs: 15000);
                string combined = (result.StdOut ?? string.Empty) + Environment.NewLine + (result.StdErr ?? string.Empty);
                int major = ParseJavaMajorVersion(combined);
                return major >= minMajorVersion;
            }
            catch
            {
                return false;
            }
        }

        public static int ParseJavaMajorVersion(string versionOutput)
        {
            if (string.IsNullOrWhiteSpace(versionOutput))
            {
                return 0;
            }

            Match match = Regex.Match(versionOutput, "version\\s+\"(\\d+)(?:\\.(\\d+))?");
            if (!match.Success)
            {
                return 0;
            }

            int first;
            if (!int.TryParse(match.Groups[1].Value, out first))
            {
                return 0;
            }

            if (first == 1 && match.Groups[2].Success)
            {
                int second;
                if (int.TryParse(match.Groups[2].Value, out second))
                {
                    return second;
                }
            }

            return first;
        }

        private static string FindJdkSubdirectory(string jdkRoot)
        {
            if (string.IsNullOrWhiteSpace(jdkRoot) || !Directory.Exists(jdkRoot))
            {
                return null;
            }

            if (File.Exists(Path.Combine(jdkRoot, "bin", "java.exe")))
            {
                return jdkRoot;
            }

            string[] subdirs = Directory.GetDirectories(jdkRoot);
            foreach (string subdir in subdirs)
            {
                if (File.Exists(Path.Combine(subdir, "bin", "java.exe")))
                {
                    return subdir;
                }
            }

            return null;
        }

        private void TrySetJavaHomeEnvironmentVariable(string javaHome)
        {
            try
            {
                Environment.SetEnvironmentVariable("JAVA_HOME", javaHome, EnvironmentVariableTarget.Process);
                Environment.SetEnvironmentVariable("JAVA_HOME", javaHome, EnvironmentVariableTarget.Machine);
                _logger.Info("Variavel de ambiente JAVA_HOME (Machine) definida para: " + javaHome);
            }
            catch
            {
                try
                {
                    Environment.SetEnvironmentVariable("JAVA_HOME", javaHome, EnvironmentVariableTarget.User);
                    _logger.Warn("Sem permissao para definir JAVA_HOME global (Machine). Definida para o usuario atual (User): " + javaHome);
                }
                catch (Exception ex)
                {
                    _logger.Warn("Nao foi possivel persistir JAVA_HOME no sistema: " + ex.Message);
                }
            }
        }

        private static void CleanDirectoryContents(string directory)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (string file in Directory.GetFiles(directory))
            {
                File.Delete(file);
            }

            foreach (string subDir in Directory.GetDirectories(directory))
            {
                Directory.Delete(subDir, true);
            }
        }
    }
}
