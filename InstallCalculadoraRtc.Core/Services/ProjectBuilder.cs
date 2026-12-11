using System;
using System.Collections.Generic;
using System.IO;
using InstallCalculadoraRtc.Core.Config;
using InstallCalculadoraRtc.Core.Infrastructure;
using InstallCalculadoraRtc.Core.Logging;

namespace InstallCalculadoraRtc.Core.Services
{
    public class ProjectBuilder
    {
        private readonly ILogger _logger;

        public ProjectBuilder(ILogger logger)
        {
            _logger = logger;
        }

        public string BuildProject(ProjectConfig project, string baseInstallDirectory, string javaHome, string fallbackDbSourcePath = null)
        {
            string projectDir = project.GetProjectDirectory(baseInstallDirectory);
            if (!Directory.Exists(projectDir))
            {
                throw new DirectoryNotFoundException("Diretorio do projeto nao encontrado: " + projectDir);
            }

            string mvnwPath = Path.Combine(projectDir, "mvnw.cmd");
            if (!File.Exists(mvnwPath))
            {
                throw new FileNotFoundException("Maven Wrapper (mvnw.cmd) nao encontrado em " + projectDir);
            }

            Dictionary<string, string> env = BuildJavaEnvironment(javaHome);

            EnsureDatabasePrepared(project, projectDir, env, fallbackDbSourcePath);

            _logger.Info(string.Format("Compilando {0} com Maven Wrapper (clean package -DskipTests)...", project.Name));
            ProcessResult buildResult = ProcessRunner.Run(
                "cmd.exe",
                "/c mvnw.cmd clean package -DskipTests --batch-mode --errors",
                projectDir,
                env,
                onOutput: line => _logger.Info(string.Format("[mvn:{0}] {1}", project.Name, line)),
                onError: line => _logger.Warn(string.Format("[mvn:{0}] {1}", project.Name, line)));

            if (buildResult.ExitCode != 0)
            {
                throw new InvalidOperationException(string.Format("Falha na compilacao Maven de {0} (codigo {1}).", project.Name, buildResult.ExitCode));
            }

            string jarFullPath = FindExecutableJar(projectDir);
            if (string.IsNullOrWhiteSpace(jarFullPath))
            {
                throw new FileNotFoundException(string.Format("Nenhum JAR executavel encontrado em {0}\\target apos o build.", projectDir));
            }

            project.JarRelativePath = MakeRelativePath(projectDir, jarFullPath);
            _logger.Info(string.Format("Build de {0} concluido. JAR gerado: {1}", project.Name, jarFullPath));
            return jarFullPath;
        }

        public void RunFlywayOnly(ProjectConfig project, string baseInstallDirectory, string javaHome, string fallbackDbSourcePath = null)
        {
            string projectDir = project.GetProjectDirectory(baseInstallDirectory);
            Dictionary<string, string> env = BuildJavaEnvironment(javaHome);
            EnsureDatabasePrepared(project, projectDir, env, fallbackDbSourcePath);
        }

        private void EnsureDatabasePrepared(ProjectConfig project, string projectDir, Dictionary<string, string> env, string fallbackDbSourcePath)
        {
            string dbFullPath = string.IsNullOrWhiteSpace(project.DbRelativePath)
                ? Path.Combine(projectDir, "calculadora", "db", "calculadora-pro.db")
                : Path.Combine(projectDir, project.DbRelativePath);

            string dbDir = Path.GetDirectoryName(dbFullPath);
            if (!string.IsNullOrWhiteSpace(dbDir) && !Directory.Exists(dbDir))
            {
                Directory.CreateDirectory(dbDir);
            }

            string flywayConfFullPath = string.IsNullOrWhiteSpace(project.FlywayConfigRelativePath)
                ? null
                : Path.Combine(projectDir, project.FlywayConfigRelativePath);

            if (!string.IsNullOrWhiteSpace(flywayConfFullPath) && File.Exists(flywayConfFullPath))
            {
                _logger.Info(string.Format("Executando migracoes Flyway para {0}...", project.Name));
                string flywayArg = project.FlywayConfigRelativePath.Replace('/', '\\');
                ProcessResult flywayResult = ProcessRunner.Run(
                    "cmd.exe",
                    string.Format("/c mvnw.cmd flyway:migrate -Dflyway.configFiles={0} --batch-mode --errors", flywayArg),
                    projectDir,
                    env,
                    onOutput: line => _logger.Info(string.Format("[flyway:{0}] {1}", project.Name, line)),
                    onError: line => _logger.Warn(string.Format("[flyway:{0}] {1}", project.Name, line)));

                if (flywayResult.ExitCode != 0)
                {
                    _logger.Warn(string.Format("Flyway retornou codigo {0} para {1}. Verificando se existe banco de fallback...", flywayResult.ExitCode, project.Name));
                }
            }
            else
            {
                _logger.Info(string.Format("Arquivo {0} nao encontrado em {1}. Verificando banco de fallback...", project.FlywayConfigRelativePath, project.Name));
            }

            if (!File.Exists(dbFullPath) || new FileInfo(dbFullPath).Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(fallbackDbSourcePath) && File.Exists(fallbackDbSourcePath))
                {
                    _logger.Info(string.Format("Copiando banco SQLite de {0} para {1}...", fallbackDbSourcePath, dbFullPath));
                    File.Copy(fallbackDbSourcePath, dbFullPath, true);
                }
                else
                {
                    _logger.Warn(string.Format("Banco SQLite nao encontrado em {0}. A aplicacao pode falhar ao iniciar no perfil '{1}'.", dbFullPath, project.SpringProfile));
                }
            }
            else if (!string.IsNullOrWhiteSpace(fallbackDbSourcePath) && File.Exists(fallbackDbSourcePath) &&
                     (string.IsNullOrWhiteSpace(flywayConfFullPath) || !File.Exists(flywayConfFullPath)))
            {
                _logger.Info(string.Format("Sincronizando banco SQLite atualizado de {0} para {1}...", fallbackDbSourcePath, dbFullPath));
                File.Copy(fallbackDbSourcePath, dbFullPath, true);
            }
        }

        private static Dictionary<string, string> BuildJavaEnvironment(string javaHome)
        {
            Dictionary<string, string> env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(javaHome))
            {
                env["JAVA_HOME"] = javaHome;
                string currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                env["PATH"] = Path.Combine(javaHome, "bin") + ";" + currentPath;
            }
            return env;
        }

        public static string FindExecutableJar(string projectDir)
        {
            string targetDir = Path.Combine(projectDir, "target");
            if (!Directory.Exists(targetDir))
            {
                return null;
            }

            string[] jars = Directory.GetFiles(targetDir, "*.jar", SearchOption.TopDirectoryOnly);
            string bestMatch = null;
            long bestSize = -1;

            foreach (string jar in jars)
            {
                string fileName = Path.GetFileName(jar);
                if (fileName.EndsWith(".jar.original", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("-sources.jar", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("-javadoc.jar", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith("-plain.jar", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long size = new FileInfo(jar).Length;
                if (size > bestSize)
                {
                    bestSize = size;
                    bestMatch = jar;
                }
            }

            return bestMatch;
        }

        private static string MakeRelativePath(string baseDir, string fullPath)
        {
            string normalizedBase = baseDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            Uri baseUri = new Uri(normalizedBase);
            Uri fullUri = new Uri(fullPath);
            string relative = Uri.UnescapeDataString(baseUri.MakeRelativeUri(fullUri).ToString());
            return relative.Replace('/', Path.DirectorySeparatorChar);
        }
    }
}
