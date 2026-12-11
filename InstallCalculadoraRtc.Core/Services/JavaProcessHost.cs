using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Logging;

namespace InstallCalculadoraRtc.Core.Services
{
    public class JavaProcessHost : IDisposable
    {
        private readonly ProjectConfig _project;
        private readonly RtcConfig _config;
        private readonly ILogger _serviceLogger;
        private readonly FileLogger _appLogger;
        private readonly object _sync = new object();

        private Process _process;
        private volatile bool _shouldRun;
        private Thread _monitorThread;

        public JavaProcessHost(ProjectConfig project, RtcConfig config, ILogger serviceLogger)
        {
            _project = project;
            _config = config;
            _serviceLogger = serviceLogger;
            _appLogger = new FileLogger(Path.Combine(config.BaseInstallDirectory, "logs"), project.Name);
        }

        public string ProjectName
        {
            get { return _project.Name; }
        }

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _process != null && !_process.HasExited;
                }
            }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_shouldRun && _process != null && !_process.HasExited)
                {
                    return;
                }

                _shouldRun = true;
                StartProcessInternal();

                if (_monitorThread == null || !_monitorThread.IsAlive)
                {
                    _monitorThread = new Thread(MonitorLoop)
                    {
                        IsBackground = true,
                        Name = "Monitor-" + _project.Name
                    };
                    _monitorThread.Start();
                }
            }
        }

        public void Stop()
        {
            Process procToStop = null;
            lock (_sync)
            {
                _shouldRun = false;
                procToStop = _process;
                _process = null;
            }

            if (procToStop != null)
            {
                try
                {
                    if (!procToStop.HasExited)
                    {
                        _serviceLogger.Info(string.Format("Parando processo Java de {0} (PID {1})...", _project.Name, procToStop.Id));
                        KillProcessTree(procToStop);
                        procToStop.WaitForExit(10000);
                    }
                }
                catch (Exception ex)
                {
                    _serviceLogger.Warn(string.Format("Erro ao parar processo Java de {0}: {1}", _project.Name, ex.Message));
                }
                finally
                {
                    procToStop.Dispose();
                }
            }
        }

        public void Restart()
        {
            Stop();
            Thread.Sleep(1000);
            Start();
        }

        private void StartProcessInternal()
        {
            string projectDir = _project.GetProjectDirectory(_config.BaseInstallDirectory);
            string jarPath = _project.GetJarFullPath(_config.BaseInstallDirectory);

            if (string.IsNullOrWhiteSpace(jarPath) || !File.Exists(jarPath))
            {
                jarPath = ProjectBuilder.FindExecutableJar(projectDir);
            }

            if (string.IsNullOrWhiteSpace(jarPath) || !File.Exists(jarPath))
            {
                _serviceLogger.Warn(string.Format("JAR executavel de {0} nao encontrado em {1}. Processo nao iniciado.", _project.Name, projectDir));
                return;
            }

            string javaHome = new OpenJdkInstaller(_serviceLogger).ResolveExistingJavaHome(_config);
            string javaExe = string.IsNullOrWhiteSpace(javaHome)
                ? "java.exe"
                : Path.Combine(javaHome, "bin", "java.exe");

            string profileArg = string.IsNullOrWhiteSpace(_project.SpringProfile)
                ? string.Empty
                : string.Format("-Dspring.profiles.active={0} ", _project.SpringProfile);

            string portArg = _project.Port > 0
                ? string.Format("-Dserver.port={0} ", _project.Port)
                : string.Empty;

            string managementPortArg = _project.ManagementPort > 0
                ? string.Format("-Dmanagement.server.port={0} ", _project.ManagementPort)
                : string.Empty;

            string arguments = string.Format("{0}{1}{2}-jar \"{3}\"", profileArg, portArg, managementPortArg, jarPath);

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = javaExe,
                Arguments = arguments,
                WorkingDirectory = projectDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            if (!string.IsNullOrWhiteSpace(javaHome))
            {
                psi.EnvironmentVariables["JAVA_HOME"] = javaHome;
            }

            Process proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null)
                {
                    _appLogger.Info(e.Data);
                }
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null)
                {
                    _appLogger.Warn(e.Data);
                }
            };

            _serviceLogger.Info(string.Format("Iniciando {0} na porta {1}: \"{2}\" {3}", _project.Name, _project.Port, javaExe, arguments));
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _process = proc;
        }

        private void MonitorLoop()
        {
            int consecutiveFailures = 0;

            while (_shouldRun)
            {
                Thread.Sleep(5000);

                if (!_shouldRun)
                {
                    break;
                }

                bool needsRestart = false;
                lock (_sync)
                {
                    if (_shouldRun && (_process == null || _process.HasExited))
                    {
                        needsRestart = true;
                    }
                }

                if (needsRestart)
                {
                    consecutiveFailures++;
                    int delayMs = Math.Min(60000, 5000 * consecutiveFailures);
                    _serviceLogger.Warn(string.Format("Processo {0} encerrou inesperadamente. Reiniciando em {1} segundos...", _project.Name, delayMs / 1000));
                    Thread.Sleep(delayMs);

                    if (!_shouldRun)
                    {
                        break;
                    }

                    lock (_sync)
                    {
                        if (_shouldRun)
                        {
                            try
                            {
                                if (_process != null)
                                {
                                    _process.Dispose();
                                    _process = null;
                                }
                                StartProcessInternal();
                            }
                            catch (Exception ex)
                            {
                                _serviceLogger.Error("Falha ao reiniciar " + _project.Name, ex);
                            }
                        }
                    }
                }
                else
                {
                    consecutiveFailures = 0;
                }
            }
        }

        private static void KillProcessTree(Process root)
        {
            try
            {
                ProcessStartInfo taskkillPsi = new ProcessStartInfo
                {
                    FileName = "taskkill.exe",
                    Arguments = string.Format("/PID {0} /T /F", root.Id),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process tk = Process.Start(taskkillPsi))
                {
                    tk.WaitForExit(5000);
                }
            }
            catch
            {
                try
                {
                    if (!root.HasExited)
                    {
                        root.Kill();
                    }
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
