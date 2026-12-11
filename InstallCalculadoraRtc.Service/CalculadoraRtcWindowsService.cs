using System;
using System.Globalization;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using System.Timers;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Logging;
using InstallCalculadoraRtc.Core.Services;

namespace InstallCalculadoraRtc.Service
{
    public class CalculadoraRtcWindowsService : ServiceBase
    {
        private readonly string _baseInstallDirectory;
        private readonly string _configPath;
        private readonly ILogger _logger;

        private RtcConfig _config;
        private JavaProcessHost _regimeRegularHost;
        private JavaProcessHost _simplesNacionalHost;
        private System.Timers.Timer _dailyCheckTimer;
        private int _isCheckingTables;

        public CalculadoraRtcWindowsService(string baseInstallDirectory = null, Action<string> consoleMirror = null)
        {
            _baseInstallDirectory = string.IsNullOrWhiteSpace(baseInstallDirectory)
                ? @"C:\CalculadoraRtc"
                : baseInstallDirectory.TrimEnd('\\', '/');
            _configPath = RtcConfig.GetDefaultConfigPath(_baseInstallDirectory);
            _logger = new FileLogger(Path.Combine(_baseInstallDirectory, "logs"), "service", consoleMirror);

            ServiceName = "CalculadoraRtcService";
            CanStop = true;
            CanPauseAndContinue = false;
            AutoLog = true;
        }

        public void StartService(string[] args)
        {
            OnStart(args);
        }

        public void StopService()
        {
            OnStop();
        }

        protected override void OnStart(string[] args)
        {
            _logger.Info("Iniciando servico CalculadoraRtcService (BaseDir: " + _baseInstallDirectory + ")...");
            _config = RtcConfig.Load(_configPath);

            _regimeRegularHost = new JavaProcessHost(_config.RegimeRegular, _config, _logger);
            _simplesNacionalHost = new JavaProcessHost(_config.SimplesNacional, _config, _logger);

            _regimeRegularHost.Start();
            _simplesNacionalHost.Start();

            // Verifica a cada 30 minutos se ja passou o horario/intervalo da checagem diaria de tabelas
            _dailyCheckTimer = new System.Timers.Timer(TimeSpan.FromMinutes(30).TotalMilliseconds);
            _dailyCheckTimer.AutoReset = true;
            _dailyCheckTimer.Elapsed += OnDailyCheckTimerElapsed;
            _dailyCheckTimer.Start();

            _logger.Info(string.Format(
                "Servico iniciado. Verificacao diaria de tabelas configurada para {0:00}:00 (intervalo minimo {1}h).",
                _config.TableCheckHourOfDay,
                _config.TableCheckIntervalHours));
        }

        protected override void OnStop()
        {
            _logger.Info("Parando servico CalculadoraRtcService...");

            if (_dailyCheckTimer != null)
            {
                _dailyCheckTimer.Stop();
                _dailyCheckTimer.Dispose();
                _dailyCheckTimer = null;
            }

            if (_simplesNacionalHost != null)
            {
                _simplesNacionalHost.Dispose();
                _simplesNacionalHost = null;
            }

            if (_regimeRegularHost != null)
            {
                _regimeRegularHost.Dispose();
                _regimeRegularHost = null;
            }

            _logger.Info("Servico CalculadoraRtcService parado.");
        }

        private void OnDailyCheckTimerElapsed(object sender, ElapsedEventArgs e)
        {
            if (Interlocked.CompareExchange(ref _isCheckingTables, 1, 0) != 0)
            {
                return;
            }

            try
            {
                _config = RtcConfig.Load(_configPath);
                if (!IsTableCheckDue(_config, DateTime.UtcNow, DateTime.Now))
                {
                    return;
                }

                _logger.Info("Horario de verificacao diaria de tabelas atingido. Iniciando checagem...");
                TableUpdateChecker checker = new TableUpdateChecker(_logger);

                checker.CheckAndUpdateAsync(
                    _config,
                    _configPath,
                    beforeRebuild: StopHostForProject,
                    afterRebuild: StartHostForProject).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.Error("Erro durante verificacao diaria de tabelas", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _isCheckingTables, 0);
            }
        }

        public static bool IsTableCheckDue(RtcConfig config, DateTime utcNow, DateTime localNow)
        {
            if (string.IsNullOrWhiteSpace(config.LastTableCheckUtc))
            {
                return localNow.Hour >= config.TableCheckHourOfDay;
            }

            DateTime lastCheckUtc;
            if (!DateTime.TryParse(
                config.LastTableCheckUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out lastCheckUtc))
            {
                return true;
            }

            if ((utcNow - lastCheckUtc).TotalHours >= config.TableCheckIntervalHours)
            {
                return true;
            }

            DateTime lastCheckLocal = lastCheckUtc.ToLocalTime();
            if (localNow.Date > lastCheckLocal.Date && localNow.Hour >= config.TableCheckHourOfDay)
            {
                return true;
            }

            return false;
        }

        private void StopHostForProject(ProjectConfig project)
        {
            if (project == null) return;

            if (_regimeRegularHost != null && string.Equals(project.Name, _regimeRegularHost.ProjectName, StringComparison.OrdinalIgnoreCase))
            {
                _regimeRegularHost.Stop();
            }
            else if (_simplesNacionalHost != null && string.Equals(project.Name, _simplesNacionalHost.ProjectName, StringComparison.OrdinalIgnoreCase))
            {
                _simplesNacionalHost.Stop();
            }
        }

        private void StartHostForProject(ProjectConfig project)
        {
            if (project == null) return;

            if (_regimeRegularHost != null && string.Equals(project.Name, _regimeRegularHost.ProjectName, StringComparison.OrdinalIgnoreCase))
            {
                _regimeRegularHost.Start();
            }
            else if (_simplesNacionalHost != null && string.Equals(project.Name, _simplesNacionalHost.ProjectName, StringComparison.OrdinalIgnoreCase))
            {
                _simplesNacionalHost.Start();
            }
        }
    }
}
