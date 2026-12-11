using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Infrastructure;
using InstallCalculadoraRtc.Core.Logging;

namespace InstallCalculadoraRtc.Core.Services
{
    public class WindowsServiceManager
    {
        private readonly ILogger _logger;

        public WindowsServiceManager(ILogger logger)
        {
            _logger = logger;
        }

        public static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public bool ServiceExists(string serviceName)
        {
            return ServiceController.GetServices().Any(s => string.Equals(s.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
        }

        public string GetServiceStatusText(string serviceName)
        {
            ServiceController svc = ServiceController.GetServices()
                .FirstOrDefault(s => string.Equals(s.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));

            if (svc == null)
            {
                return "Nao instalado";
            }

            try
            {
                return svc.Status.ToString();
            }
            finally
            {
                svc.Dispose();
            }
        }

        public void InstallAndStart(RtcConfig config, string sourceBinaryDirectory)
        {
            EnsureAdministrator("instalar o servico Windows");

            string serviceDir = Path.Combine(config.BaseInstallDirectory, "service");
            Directory.CreateDirectory(serviceDir);

            string serviceExeSource = Path.Combine(sourceBinaryDirectory, "InstallCalculadoraRtc.Service.exe");
            string coreDllSource = Path.Combine(sourceBinaryDirectory, "InstallCalculadoraRtc.Core.dll");
            string serviceConfigSource = Path.Combine(sourceBinaryDirectory, "InstallCalculadoraRtc.Service.exe.config");

            if (!File.Exists(serviceExeSource))
            {
                throw new FileNotFoundException("Executavel do servico nao encontrado em: " + serviceExeSource);
            }

            if (ServiceExists(config.ServiceName))
            {
                _logger.Info("Servico existente detectado. Parando antes de atualizar binarios...");
                StopService(config.ServiceName);
                Thread.Sleep(1500);
            }

            string serviceExeDest = Path.Combine(serviceDir, "InstallCalculadoraRtc.Service.exe");
            File.Copy(serviceExeSource, serviceExeDest, true);

            if (File.Exists(coreDllSource))
            {
                File.Copy(coreDllSource, Path.Combine(serviceDir, "InstallCalculadoraRtc.Core.dll"), true);
            }

            if (File.Exists(serviceConfigSource))
            {
                File.Copy(serviceConfigSource, Path.Combine(serviceDir, "InstallCalculadoraRtc.Service.exe.config"), true);
            }

            string binPathArg = string.Format("\\\"{0}\\\" --base-dir \\\"{1}\\\"", serviceExeDest, config.BaseInstallDirectory);

            if (!ServiceExists(config.ServiceName))
            {
                _logger.Info(string.Format("Criando servico Windows '{0}'...", config.ServiceName));
                ProcessResult createRes = ProcessRunner.Run(
                    "sc.exe",
                    string.Format("create \"{0}\" binPath= \"{1}\" start= auto DisplayName= \"{2}\"",
                        config.ServiceName, binPathArg, config.ServiceDisplayName));

                if (createRes.ExitCode != 0)
                {
                    throw new InvalidOperationException("Falha ao criar servico via sc.exe: " + createRes.StdOut + " " + createRes.StdErr);
                }
            }
            else
            {
                _logger.Info(string.Format("Atualizando configuracao do servico Windows '{0}'...", config.ServiceName));
                ProcessResult configRes = ProcessRunner.Run(
                    "sc.exe",
                    string.Format("config \"{0}\" binPath= \"{1}\" start= auto DisplayName= \"{2}\"",
                        config.ServiceName, binPathArg, config.ServiceDisplayName));

                if (configRes.ExitCode != 0)
                {
                    throw new InvalidOperationException("Falha ao configurar servico via sc.exe: " + configRes.StdOut + " " + configRes.StdErr);
                }
            }

            ProcessRunner.Run("sc.exe", string.Format("description \"{0}\" \"{1}\"", config.ServiceName, config.ServiceDescription));
            ProcessRunner.Run("sc.exe", string.Format("failure \"{0}\" reset= 86400 actions= restart/10000/restart/30000/restart/60000", config.ServiceName));

            StartService(config.ServiceName);
            _logger.Info(string.Format("Servico '{0}' instalado e em execucao.", config.ServiceName));
        }

        public void StartService(string serviceName)
        {
            EnsureAdministrator("iniciar o servico Windows");

            using (ServiceController sc = new ServiceController(serviceName))
            {
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    return;
                }

                if (sc.Status == ServiceControllerStatus.StartPending)
                {
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    return;
                }

                _logger.Info("Iniciando servico " + serviceName + "...");
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }

        public void StopService(string serviceName)
        {
            if (!ServiceExists(serviceName))
            {
                return;
            }

            EnsureAdministrator("parar o servico Windows");

            using (ServiceController sc = new ServiceController(serviceName))
            {
                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    return;
                }

                if (sc.Status != ServiceControllerStatus.StopPending)
                {
                    _logger.Info("Parando servico " + serviceName + "...");
                    sc.Stop();
                }

                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
        }

        public void Uninstall(string serviceName)
        {
            EnsureAdministrator("desinstalar o servico Windows");

            if (!ServiceExists(serviceName))
            {
                _logger.Info("Servico '" + serviceName + "' nao esta instalado.");
                return;
            }

            StopService(serviceName);
            Thread.Sleep(1000);

            _logger.Info("Removendo servico '" + serviceName + "'...");
            ProcessResult deleteRes = ProcessRunner.Run("sc.exe", string.Format("delete \"{0}\"", serviceName));
            if (deleteRes.ExitCode != 0)
            {
                throw new InvalidOperationException("Falha ao remover servico via sc.exe: " + deleteRes.StdOut + " " + deleteRes.StdErr);
            }

            _logger.Info("Servico '" + serviceName + "' removido com sucesso.");
        }

        private static void EnsureAdministrator(string actionDescription)
        {
            if (!IsAdministrator())
            {
                throw new UnauthorizedAccessException(
                    "Privilegios de Administrador sao necessarios para " + actionDescription + ". Execute o terminal como Administrador.");
            }
        }
    }
}
