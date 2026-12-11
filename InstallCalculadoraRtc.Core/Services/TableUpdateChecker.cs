using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Logging;

namespace InstallCalculadoraRtc.Core.Services
{
    public class TableCheckSummary
    {
        public bool RegimeRegularUpdated { get; set; }
        public bool RegimeRegularTablesChanged { get; set; }
        public bool SimplesNacionalUpdated { get; set; }
        public bool SimplesNacionalTablesChanged { get; set; }
        public DateTime CheckedAtUtc { get; set; }

        public bool AnyChange
        {
            get { return RegimeRegularUpdated || RegimeRegularTablesChanged || SimplesNacionalUpdated || SimplesNacionalTablesChanged; }
        }
    }

    public class TableUpdateChecker
    {
        private readonly ILogger _logger;
        private readonly ProjectDownloader _downloader;
        private readonly ProjectBuilder _builder;

        public TableUpdateChecker(ILogger logger)
        {
            _logger = logger;
            _downloader = new ProjectDownloader(logger);
            _builder = new ProjectBuilder(logger);
        }

        public async Task<TableCheckSummary> CheckAndUpdateAsync(
            RtcConfig config,
            string configPath,
            Action<ProjectConfig> beforeRebuild = null,
            Action<ProjectConfig> afterRebuild = null)
        {
            TableCheckSummary summary = new TableCheckSummary
            {
                CheckedAtUtc = DateTime.UtcNow
            };

            string reposRoot = Path.Combine(config.BaseInstallDirectory, "repos");
            string javaHome = new OpenJdkInstaller(_logger).ResolveExistingJavaHome(config);

            _logger.Info("Iniciando verificacao de alteracoes nas tabelas e repositorios da Calculadora RTC...");

            // 1. Verificar Regime Regular
            bool regimeChanged = await ProcessProjectUpdateAsync(
                config.RegimeRegular,
                config,
                reposRoot,
                javaHome,
                null,
                beforeRebuild,
                afterRebuild,
                isTableChanged => summary.RegimeRegularTablesChanged = isTableChanged,
                isRepoUpdated => summary.RegimeRegularUpdated = isRepoUpdated).ConfigureAwait(false);

            string regimeDbPath = config.RegimeRegular.GetDbFullPath(config.BaseInstallDirectory);

            // 2. Verificar Simples Nacional
            bool simplesChanged = await ProcessProjectUpdateAsync(
                config.SimplesNacional,
                config,
                reposRoot,
                javaHome,
                regimeDbPath,
                beforeRebuild,
                afterRebuild,
                isTableChanged => summary.SimplesNacionalTablesChanged = isTableChanged,
                isRepoUpdated => summary.SimplesNacionalUpdated = isRepoUpdated).ConfigureAwait(false);

            // Se o Regime Regular teve alteracao nas tabelas e o Simples Nacional usa copia do banco dele (sem flyway proprio), sincroniza e reinicia o Simples Nacional
            if (summary.RegimeRegularTablesChanged && !simplesChanged)
            {
                string simplesDir = config.SimplesNacional.GetProjectDirectory(config.BaseInstallDirectory);
                string simplesFlyway = string.IsNullOrWhiteSpace(config.SimplesNacional.FlywayConfigRelativePath)
                    ? null
                    : Path.Combine(simplesDir, config.SimplesNacional.FlywayConfigRelativePath);

                if ((string.IsNullOrWhiteSpace(simplesFlyway) || !File.Exists(simplesFlyway)) &&
                    !string.IsNullOrWhiteSpace(regimeDbPath) && File.Exists(regimeDbPath))
                {
                    _logger.Info("Tabelas do Regime Regular foram alteradas; sincronizando banco SQLite do Simples Nacional...");
                    if (beforeRebuild != null) beforeRebuild(config.SimplesNacional);
                    try
                    {
                        string simplesDbPath = config.SimplesNacional.GetDbFullPath(config.BaseInstallDirectory);
                        string simplesDbDir = Path.GetDirectoryName(simplesDbPath);
                        if (!string.IsNullOrWhiteSpace(simplesDbDir))
                        {
                            Directory.CreateDirectory(simplesDbDir);
                        }
                        File.Copy(regimeDbPath, simplesDbPath, true);
                        summary.SimplesNacionalTablesChanged = true;
                    }
                    finally
                    {
                        if (afterRebuild != null) afterRebuild(config.SimplesNacional);
                    }
                }
            }

            config.LastTableCheckUtc = summary.CheckedAtUtc.ToString("o");
            if (!string.IsNullOrWhiteSpace(configPath))
            {
                config.Save(configPath);
            }

            if (!summary.AnyChange)
            {
                _logger.Info("Verificacao concluida: nenhuma alteracao encontrada nas tabelas ou repositorios.");
            }
            else
            {
                _logger.Info(string.Format(
                    "Verificacao concluida com atualizacoes. RegimeRegular(repo={0}, tabelas={1}), SimplesNacional(repo={2}, tabelas={3}).",
                    summary.RegimeRegularUpdated, summary.RegimeRegularTablesChanged,
                    summary.SimplesNacionalUpdated, summary.SimplesNacionalTablesChanged));
            }

            return summary;
        }

        private async Task<bool> ProcessProjectUpdateAsync(
            ProjectConfig project,
            RtcConfig config,
            string reposRoot,
            string javaHome,
            string fallbackDbSourcePath,
            Action<ProjectConfig> beforeRebuild,
            Action<ProjectConfig> afterRebuild,
            Action<bool> setTableChanged,
            Action<bool> setRepoUpdated)
        {
            string projectDir = project.GetProjectDirectory(config.BaseInstallDirectory);
            string hashBefore = ComputeTableFilesHash(projectDir);

            DownloadResult download = await _downloader.DownloadOrUpdateAsync(project, reposRoot).ConfigureAwait(false);
            string hashAfter = ComputeTableFilesHash(projectDir);

            bool tablesChanged = !string.Equals(hashBefore, hashAfter, StringComparison.OrdinalIgnoreCase) ||
                                 (!string.IsNullOrWhiteSpace(project.LastFlywayHash) &&
                                  !string.Equals(project.LastFlywayHash, hashAfter, StringComparison.OrdinalIgnoreCase)) ||
                                 HasTableFileInChanges(download.ChangedFiles);

            setTableChanged(tablesChanged);
            setRepoUpdated(download.Updated);

            if (!download.Updated && !tablesChanged)
            {
                project.LastFlywayHash = hashAfter;
                return false;
            }

            _logger.Info(string.Format(
                "Alteracoes detectadas em {0} (tabelasAlteradas={1}, codigoAtualizado={2}). Reaplicando Flyway e recompilando...",
                project.Name, tablesChanged, download.Updated));

            if (beforeRebuild != null)
            {
                beforeRebuild(project);
            }

            try
            {
                if (string.IsNullOrWhiteSpace(javaHome))
                {
                    throw new InvalidOperationException("JAVA_HOME valido nao encontrado para recompilar " + project.Name);
                }

                _builder.BuildProject(project, config.BaseInstallDirectory, javaHome, fallbackDbSourcePath);
                project.LastFlywayHash = hashAfter;
            }
            finally
            {
                if (afterRebuild != null)
                {
                    afterRebuild(project);
                }
            }

            return true;
        }

        public static string ComputeTableFilesHash(string projectDir)
        {
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
            {
                return string.Empty;
            }

            List<string> filesToHash = new List<string>();
            CollectTableFiles(projectDir, projectDir, filesToHash);
            filesToHash.Sort(StringComparer.OrdinalIgnoreCase);

            using (SHA256 sha = SHA256.Create())
            {
                foreach (string relativePath in filesToHash)
                {
                    string fullPath = Path.Combine(projectDir, relativePath);
                    byte[] pathBytes = Encoding.UTF8.GetBytes(relativePath.ToLowerInvariant() + "\n");
                    sha.TransformBlock(pathBytes, 0, pathBytes.Length, null, 0);

                    byte[] contentBytes = File.ReadAllBytes(fullPath);
                    sha.TransformBlock(contentBytes, 0, contentBytes.Length, null, 0);
                }

                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static void CollectTableFiles(string rootDir, string currentDir, List<string> results)
        {
            foreach (string file in Directory.GetFiles(currentDir))
            {
                string ext = Path.GetExtension(file);
                string rel = file.Substring(rootDir.Length).TrimStart('\\', '/').Replace('/', '\\');

                bool inFlyway = rel.StartsWith(@"flyway\", StringComparison.OrdinalIgnoreCase);
                bool inTabelas = rel.StartsWith(@"tabelas\", StringComparison.OrdinalIgnoreCase);
                bool isTableExt = string.Equals(ext, ".sql", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(ext, ".conf", StringComparison.OrdinalIgnoreCase);

                if (inFlyway || inTabelas || isTableExt)
                {
                    results.Add(rel);
                }
            }

            foreach (string subDir in Directory.GetDirectories(currentDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (string.Equals(dirName, ".git", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dirName, "target", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dirName, ".mvn", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                CollectTableFiles(rootDir, subDir, results);
            }
        }

        private static bool HasTableFileInChanges(List<string> changedFiles)
        {
            if (changedFiles == null || changedFiles.Count == 0)
            {
                return false;
            }

            return changedFiles.Any(f =>
                f.StartsWith("flyway/", StringComparison.OrdinalIgnoreCase) ||
                f.StartsWith("tabelas/", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
        }
    }
}
