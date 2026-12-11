using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Logging;
using InstallCalculadoraRtc.Core.Services;

namespace InstallCalculadoraRtc
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            string baseDir = ParseOptionValue(args, "--base-dir") ?? @"C:\CalculadoraRtc";
            string configPath = RtcConfig.GetDefaultConfigPath(baseDir);
            RtcConfig config = RtcConfig.Load(configPath);
            config.BaseInstallDirectory = baseDir;

            ILogger logger = new FileLogger(Path.Combine(baseDir, "logs"), "installer", Console.WriteLine);

            string command = GetCommandFlag(args);
            if (!string.IsNullOrWhiteSpace(command))
            {
                return ExecuteCommand(command, config, configPath, logger);
            }

            return RunInteractiveMenu(config, configPath, logger);
        }

        private static int RunInteractiveMenu(RtcConfig config, string configPath, ILogger logger)
        {
            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("============================================================");
                Console.WriteLine("  Instalador & Gerenciador - Calculadora RTC (Receita Federal)");
                Console.WriteLine("============================================================");
                Console.WriteLine("Diretorio base: " + config.BaseInstallDirectory);
                Console.WriteLine("1. Instalacao completa (OpenJDK 25 + Download + Build + Servico)");
                Console.WriteLine("2. Instalar / verificar OpenJDK 25");
                Console.WriteLine("3. Baixar / atualizar repositorios GitHub");
                Console.WriteLine("4. Compilar projetos (Flyway + Maven)");
                Console.WriteLine("5. Instalar e iniciar servico Windows");
                Console.WriteLine("6. Parar e desinstalar servico Windows");
                Console.WriteLine("7. Verificar alteracoes nas tabelas agora");
                Console.WriteLine("8. Exibir status atual");
                Console.WriteLine("0. Sair");
                Console.Write("Escolha uma opcao: ");

                string choice = Console.ReadLine();
                Console.WriteLine();

                switch (choice == null ? string.Empty : choice.Trim())
                {
                    case "1":
                        ExecuteCommand("--install-all", config, configPath, logger);
                        break;
                    case "2":
                        ExecuteCommand("--install-jdk", config, configPath, logger);
                        break;
                    case "3":
                        ExecuteCommand("--download", config, configPath, logger);
                        break;
                    case "4":
                        ExecuteCommand("--build", config, configPath, logger);
                        break;
                    case "5":
                        ExecuteCommand("--install-service", config, configPath, logger);
                        break;
                    case "6":
                        ExecuteCommand("--uninstall-service", config, configPath, logger);
                        break;
                    case "7":
                        ExecuteCommand("--check-tables", config, configPath, logger);
                        break;
                    case "8":
                        ExecuteCommand("--status", config, configPath, logger);
                        break;
                    case "0":
                        return 0;
                    default:
                        Console.WriteLine("Opcao invalida.");
                        break;
                }
            }
        }

        private static int ExecuteCommand(string command, RtcConfig config, string configPath, ILogger logger)
        {
            try
            {
                switch (command.ToLowerInvariant())
                {
                    case "--help":
                    case "-h":
                        PrintHelp();
                        return 0;

                    case "--install-all":
                        RunInstallAllAsync(config, configPath, logger).GetAwaiter().GetResult();
                        return 0;

                    case "--install-jdk":
                        InstallJdkAsync(config, configPath, logger).GetAwaiter().GetResult();
                        return 0;

                    case "--download":
                        DownloadProjectsAsync(config, configPath, logger).GetAwaiter().GetResult();
                        return 0;

                    case "--build":
                        BuildProjects(config, configPath, logger);
                        return 0;

                    case "--install-service":
                        InstallService(config, configPath, logger);
                        return 0;

                    case "--uninstall-service":
                        UninstallService(config, logger);
                        return 0;

                    case "--check-tables":
                        CheckTablesNowAsync(config, configPath, logger).GetAwaiter().GetResult();
                        return 0;

                    case "--status":
                        PrintStatus(config, configPath, logger);
                        return 0;

                    default:
                        Console.WriteLine("Comando desconhecido: " + command);
                        PrintHelp();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                logger.Error("Falha ao executar " + command, ex);
                return 1;
            }
        }

        private static async Task RunInstallAllAsync(RtcConfig config, string configPath, ILogger logger)
        {
            logger.Info("Iniciando instalacao completa da Calculadora RTC...");
            await InstallJdkAsync(config, configPath, logger).ConfigureAwait(false);
            await DownloadProjectsAsync(config, configPath, logger).ConfigureAwait(false);
            BuildProjects(config, configPath, logger);
            config.LastTableCheckUtc = DateTime.UtcNow.ToString("o");
            config.Save(configPath);
            InstallService(config, configPath, logger);
            logger.Info("Instalacao completa finalizada com sucesso!");
        }

        private static async Task InstallJdkAsync(RtcConfig config, string configPath, ILogger logger)
        {
            OpenJdkInstaller jdkInstaller = new OpenJdkInstaller(logger);
            await jdkInstaller.EnsureInstalledAsync(config).ConfigureAwait(false);
            config.Save(configPath);
        }

        private static async Task DownloadProjectsAsync(RtcConfig config, string configPath, ILogger logger)
        {
            string reposRoot = Path.Combine(config.BaseInstallDirectory, "repos");
            ProjectDownloader downloader = new ProjectDownloader(logger);

            await downloader.DownloadOrUpdateAsync(config.RegimeRegular, reposRoot).ConfigureAwait(false);
            config.RegimeRegular.LastFlywayHash = TableUpdateChecker.ComputeTableFilesHash(
                config.RegimeRegular.GetProjectDirectory(config.BaseInstallDirectory));

            await downloader.DownloadOrUpdateAsync(config.SimplesNacional, reposRoot).ConfigureAwait(false);
            config.SimplesNacional.LastFlywayHash = TableUpdateChecker.ComputeTableFilesHash(
                config.SimplesNacional.GetProjectDirectory(config.BaseInstallDirectory));

            config.Save(configPath);
        }

        private static void BuildProjects(RtcConfig config, string configPath, ILogger logger)
        {
            OpenJdkInstaller jdkInstaller = new OpenJdkInstaller(logger);
            string javaHome = jdkInstaller.ResolveExistingJavaHome(config);
            if (string.IsNullOrWhiteSpace(javaHome))
            {
                throw new InvalidOperationException("OpenJDK " + config.OpenJdkVersion + "+ nao encontrado. Execute --install-jdk primeiro.");
            }

            ProjectBuilder builder = new ProjectBuilder(logger);

            builder.BuildProject(config.RegimeRegular, config.BaseInstallDirectory, javaHome, null);
            string regimeDbPath = config.RegimeRegular.GetDbFullPath(config.BaseInstallDirectory);

            builder.BuildProject(config.SimplesNacional, config.BaseInstallDirectory, javaHome, regimeDbPath);

            config.RegimeRegular.LastFlywayHash = TableUpdateChecker.ComputeTableFilesHash(
                config.RegimeRegular.GetProjectDirectory(config.BaseInstallDirectory));
            config.SimplesNacional.LastFlywayHash = TableUpdateChecker.ComputeTableFilesHash(
                config.SimplesNacional.GetProjectDirectory(config.BaseInstallDirectory));

            config.Save(configPath);
        }

        private static void InstallService(RtcConfig config, string configPath, ILogger logger)
        {
            config.Save(configPath);
            WindowsServiceManager manager = new WindowsServiceManager(logger);
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            manager.InstallAndStart(config, exeDir);
        }

        private static void UninstallService(RtcConfig config, ILogger logger)
        {
            WindowsServiceManager manager = new WindowsServiceManager(logger);
            manager.Uninstall(config.ServiceName);
        }

        private static async Task CheckTablesNowAsync(RtcConfig config, string configPath, ILogger logger)
        {
            WindowsServiceManager serviceManager = new WindowsServiceManager(logger);
            bool serviceWasRunning = serviceManager.ServiceExists(config.ServiceName) &&
                                     string.Equals(serviceManager.GetServiceStatusText(config.ServiceName), "Running", StringComparison.OrdinalIgnoreCase);
            bool serviceStoppedForUpdate = false;

            TableUpdateChecker checker = new TableUpdateChecker(logger);
            try
            {
                await checker.CheckAndUpdateAsync(
                    config,
                    configPath,
                    beforeRebuild: project =>
                    {
                        if (serviceWasRunning && !serviceStoppedForUpdate)
                        {
                            logger.Info("Parando servico Windows temporariamente para atualizar arquivos...");
                            serviceManager.StopService(config.ServiceName);
                            serviceStoppedForUpdate = true;
                        }
                    },
                    afterRebuild: null).ConfigureAwait(false);
            }
            finally
            {
                if (serviceStoppedForUpdate)
                {
                    logger.Info("Reiniciando servico Windows apos atualizacao...");
                    serviceManager.StartService(config.ServiceName);
                }
            }
        }

        private static void PrintStatus(RtcConfig config, string configPath, ILogger logger)
        {
            OpenJdkInstaller jdkInstaller = new OpenJdkInstaller(logger);
            string resolvedJava = jdkInstaller.ResolveExistingJavaHome(config);
            WindowsServiceManager serviceManager = new WindowsServiceManager(logger);
            string serviceStatus = serviceManager.GetServiceStatusText(config.ServiceName);

            Console.WriteLine("================ STATUS CALCULADORA RTC ================");
            Console.WriteLine("Diretorio base        : " + config.BaseInstallDirectory);
            Console.WriteLine("Arquivo config.json   : " + (File.Exists(configPath) ? configPath : configPath + " (nao salvo ainda)"));
            Console.WriteLine("OpenJDK {0}+           : {1}", config.OpenJdkVersion, string.IsNullOrWhiteSpace(resolvedJava) ? "Nao instalado" : resolvedJava);
            Console.WriteLine("Servico Windows ({0}): {1}", config.ServiceName, serviceStatus);
            Console.WriteLine("Ultima checagem tabelas: " + (string.IsNullOrWhiteSpace(config.LastTableCheckUtc) ? "Nunca" : config.LastTableCheckUtc));
            PrintProjectStatus(config.RegimeRegular, config.BaseInstallDirectory);
            PrintProjectStatus(config.SimplesNacional, config.BaseInstallDirectory);
            Console.WriteLine("========================================================");
        }

        private static void PrintProjectStatus(ProjectConfig project, string baseDir)
        {
            string projDir = project.GetProjectDirectory(baseDir);
            string dbPath = project.GetDbFullPath(baseDir);
            string jarPath = project.GetJarFullPath(baseDir);
            if (string.IsNullOrWhiteSpace(jarPath) && Directory.Exists(projDir))
            {
                jarPath = ProjectBuilder.FindExecutableJar(projDir);
            }

            Console.WriteLine("--- " + project.Name + " ---");
            Console.WriteLine("  Repositorio : " + project.RepoUrl);
            Console.WriteLine("  Diretorio   : " + (Directory.Exists(projDir) ? projDir : "Nao baixado"));
            Console.WriteLine("  Porta/Perfil: " + project.Port + " / " + project.SpringProfile);
            Console.WriteLine("  Banco SQLite: " + (!string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath) ? dbPath : "Nao gerado"));
            Console.WriteLine("  JAR         : " + (!string.IsNullOrWhiteSpace(jarPath) && File.Exists(jarPath) ? jarPath : "Nao compilado"));
            Console.WriteLine("  Commit SHA  : " + (string.IsNullOrWhiteSpace(project.LastCommitSha) ? "(desconhecido)" : project.LastCommitSha));
        }

        private static void PrintHelp()
        {
            Console.WriteLine("Uso: InstallCalculadoraRtc.exe [opcao] [--base-dir <caminho>]");
            Console.WriteLine("Opcoes:");
            Console.WriteLine("  --install-all         Instala OpenJDK 25, baixa repositorios, compila e instala o servico");
            Console.WriteLine("  --install-jdk         Instala ou valida OpenJDK 25");
            Console.WriteLine("  --download            Clona ou atualiza os repositorios da Receita Federal");
            Console.WriteLine("  --build               Executa Flyway e compila ambos os projetos via Maven Wrapper");
            Console.WriteLine("  --install-service     Instala e inicia o servico Windows CalculadoraRtcService");
            Console.WriteLine("  --uninstall-service   Para e remove o servico Windows CalculadoraRtcService");
            Console.WriteLine("  --check-tables        Verifica imediatamente se houve alteracoes nas tabelas");
            Console.WriteLine("  --status              Exibe o estado atual da instalacao e do servico");
            Console.WriteLine("  --base-dir <caminho>  Define o diretorio base (padrao: C:\\CalculadoraRtc)");
            Console.WriteLine("  --help                Exibe esta ajuda");
        }

        private static string ParseOptionValue(string[] args, string optionName)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static string GetCommandFlag(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--base-dir", StringComparison.OrdinalIgnoreCase))
                {
                    i++; // pula o valor de --base-dir
                    continue;
                }
                if (arg.StartsWith("-", StringComparison.Ordinal))
                {
                    return arg;
                }
            }
            return null;
        }
    }
}
