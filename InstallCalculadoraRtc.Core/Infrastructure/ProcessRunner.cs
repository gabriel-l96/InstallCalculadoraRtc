using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace InstallCalculadoraRtc.Core.Infrastructure
{
    public class ProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
    }

    public static class ProcessRunner
    {
        public static ProcessResult Run(
            string fileName,
            string arguments,
            string workingDirectory = null,
            IDictionary<string, string> environmentVariables = null,
            Action<string> onOutput = null,
            Action<string> onError = null,
            int timeoutMs = 0)
        {
            StringBuilder stdOutBuilder = new StringBuilder();
            StringBuilder stdErrBuilder = new StringBuilder();

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }

            if (environmentVariables != null)
            {
                foreach (KeyValuePair<string, string> kvp in environmentVariables)
                {
                    psi.EnvironmentVariables[kvp.Key] = kvp.Value;
                }
            }

            using (Process process = new Process())
            {
                process.StartInfo = psi;

                process.OutputDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        lock (stdOutBuilder)
                        {
                            stdOutBuilder.AppendLine(e.Data);
                        }
                        if (onOutput != null)
                        {
                            onOutput(e.Data);
                        }
                    }
                };

                process.ErrorDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        lock (stdErrBuilder)
                        {
                            stdErrBuilder.AppendLine(e.Data);
                        }
                        if (onError != null)
                        {
                            onError(e.Data);
                        }
                    }
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                if (timeoutMs > 0)
                {
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch
                        {
                        }
                        throw new TimeoutException(string.Format("Processo '{0} {1}' excedeu o tempo limite de {2} ms.", fileName, arguments, timeoutMs));
                    }
                    // Ensure async output buffers are flushed
                    process.WaitForExit();
                }
                else
                {
                    process.WaitForExit();
                }

                return new ProcessResult
                {
                    ExitCode = process.ExitCode,
                    StdOut = stdOutBuilder.ToString(),
                    StdErr = stdErrBuilder.ToString()
                };
            }
        }
    }
}
