using System;
using System.Collections.Generic;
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
    public class DownloadResult
    {
        public bool Updated { get; set; }
        public bool IsFreshClone { get; set; }
        public string PreviousCommitSha { get; set; }
        public string CurrentCommitSha { get; set; }
        public List<string> ChangedFiles { get; set; }

        public DownloadResult()
        {
            ChangedFiles = new List<string>();
        }
    }

    public class ProjectDownloader
    {
        private readonly ILogger _logger;

        public ProjectDownloader(ILogger logger)
        {
            _logger = logger;
        }

        public async Task<DownloadResult> DownloadOrUpdateAsync(ProjectConfig project, string reposRoot)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Directory.CreateDirectory(reposRoot);

            string projectDir = Path.Combine(reposRoot, project.FolderName);
            bool gitAvailable = IsGitAvailable();

            if (gitAvailable)
            {
                return DownloadOrUpdateWithGit(project, reposRoot, projectDir);
            }

            _logger.Warn("Git CLI nao encontrado no PATH. Usando download direto via HTTPS ZIP do GitHub.");
            return await DownloadOrUpdateViaZipAsync(project, projectDir).ConfigureAwait(false);
        }

        private DownloadResult DownloadOrUpdateWithGit(ProjectConfig project, string reposRoot, string projectDir)
        {
            DownloadResult result = new DownloadResult();

            if (!Directory.Exists(Path.Combine(projectDir, ".git")))
            {
                if (Directory.Exists(projectDir) && Directory.GetFileSystemEntries(projectDir).Length > 0)
                {
                    string backupDir = projectDir + "_bak_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    _logger.Warn("Diretorio existente sem .git encontrado. Movendo para " + backupDir);
                    Directory.Move(projectDir, backupDir);
                }

                _logger.Info(string.Format("Clonando {0} em {1}...", project.RepoUrl, projectDir));
                ProcessResult cloneRes = ProcessRunner.Run(
                    "git",
                    string.Format("clone --branch \"{0}\" \"{1}\" \"{2}\"", project.Branch, project.RepoUrl, projectDir),
                    reposRoot,
                    onOutput: line => _logger.Info("[git] " + line),
                    onError: line => _logger.Info("[git] " + line));

                if (cloneRes.ExitCode != 0)
                {
                    throw new InvalidOperationException("Falha ao clonar repositorio " + project.RepoUrl + ": " + cloneRes.StdErr);
                }

                string sha = GetGitHeadSha(projectDir);
                result.Updated = true;
                result.IsFreshClone = true;
                result.CurrentCommitSha = sha;
                project.LastCommitSha = sha;
                return result;
            }

            string beforeSha = GetGitHeadSha(projectDir);
            result.PreviousCommitSha = beforeSha;

            _logger.Info(string.Format("Verificando atualizacoes Git em {0}...", project.Name));
            ProcessResult fetchRes = ProcessRunner.Run("git", "fetch origin " + project.Branch, projectDir);
            if (fetchRes.ExitCode != 0)
            {
                throw new InvalidOperationException("Falha ao executar git fetch em " + projectDir + ": " + fetchRes.StdErr);
            }

            string remoteSha = GetGitRefSha(projectDir, "origin/" + project.Branch);
            if (!string.IsNullOrWhiteSpace(beforeSha) && string.Equals(beforeSha, remoteSha, StringComparison.OrdinalIgnoreCase))
            {
                result.Updated = false;
                result.CurrentCommitSha = beforeSha;
                project.LastCommitSha = beforeSha;
                _logger.Info(string.Format("{0} ja esta atualizado (commit {1}).", project.Name, ShortSha(beforeSha)));
                return result;
            }

            if (!string.IsNullOrWhiteSpace(beforeSha) && !string.IsNullOrWhiteSpace(remoteSha))
            {
                ProcessResult diffRes = ProcessRunner.Run("git", string.Format("diff --name-only {0} {1}", beforeSha, remoteSha), projectDir);
                if (diffRes.ExitCode == 0 && !string.IsNullOrWhiteSpace(diffRes.StdOut))
                {
                    string[] lines = diffRes.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string line in lines)
                    {
                        result.ChangedFiles.Add(line.Trim());
                    }
                }
            }

            _logger.Info(string.Format("Atualizando {0} ({1} -> {2})...", project.Name, ShortSha(beforeSha), ShortSha(remoteSha)));
            ProcessResult resetRes = ProcessRunner.Run(
                "git",
                "reset --hard origin/" + project.Branch,
                projectDir,
                onOutput: line => _logger.Info("[git] " + line),
                onError: line => _logger.Info("[git] " + line));

            if (resetRes.ExitCode != 0)
            {
                throw new InvalidOperationException("Falha ao atualizar repositorio " + projectDir + ": " + resetRes.StdErr);
            }

            string afterSha = GetGitHeadSha(projectDir);
            result.Updated = !string.Equals(beforeSha, afterSha, StringComparison.OrdinalIgnoreCase);
            result.CurrentCommitSha = afterSha;
            project.LastCommitSha = afterSha;
            return result;
        }

        private async Task<DownloadResult> DownloadOrUpdateViaZipAsync(ProjectConfig project, string projectDir)
        {
            DownloadResult result = new DownloadResult();
            string remoteSha = await GetRemoteBranchShaViaApiAsync(project).ConfigureAwait(false);
            result.PreviousCommitSha = project.LastCommitSha;

            if (Directory.Exists(projectDir) &&
                !string.IsNullOrWhiteSpace(remoteSha) &&
                string.Equals(project.LastCommitSha, remoteSha, StringComparison.OrdinalIgnoreCase))
            {
                result.Updated = false;
                result.CurrentCommitSha = remoteSha;
                _logger.Info(string.Format("{0} ja esta na revisao mais recente ({1}).", project.Name, ShortSha(remoteSha)));
                return result;
            }

            string zipUrl = string.Format("{0}/archive/refs/heads/{1}.zip", project.RepoUrl.TrimEnd('/'), project.Branch);
            string tempZip = Path.Combine(Path.GetTempPath(), project.FolderName + "-" + Guid.NewGuid().ToString("N") + ".zip");
            string tempExtract = Path.Combine(Path.GetTempPath(), project.FolderName + "-extract-" + Guid.NewGuid().ToString("N"));

            _logger.Info("Baixando arquivo ZIP do repositorio: " + zipUrl);

            try
            {
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromMinutes(10);
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("InstallCalculadoraRtc/1.0");
                    byte[] data = await client.GetByteArrayAsync(zipUrl).ConfigureAwait(false);
                    File.WriteAllBytes(tempZip, data);
                }

                Directory.CreateDirectory(tempExtract);
                ZipFile.ExtractToDirectory(tempZip, tempExtract);

                string[] extractedRoots = Directory.GetDirectories(tempExtract);
                string sourceDir = extractedRoots.Length == 1 ? extractedRoots[0] : tempExtract;

                result.IsFreshClone = !Directory.Exists(projectDir);
                CopyDirectoryPreserveDbAndTarget(sourceDir, projectDir);

                result.Updated = true;
                result.CurrentCommitSha = remoteSha ?? DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                project.LastCommitSha = result.CurrentCommitSha;
                return result;
            }
            finally
            {
                TryDeleteFile(tempZip);
                TryDeleteDirectory(tempExtract);
            }
        }

        private async Task<string> GetRemoteBranchShaViaApiAsync(ProjectConfig project)
        {
            try
            {
                Uri repoUri = new Uri(project.RepoUrl.TrimEnd('/'));
                string ownerRepo = repoUri.AbsolutePath.Trim('/');
                if (ownerRepo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                {
                    ownerRepo = ownerRepo.Substring(0, ownerRepo.Length - 4);
                }

                string apiUrl = string.Format("https://api.github.com/repos/{0}/commits/{1}", ownerRepo, project.Branch);
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(30);
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("InstallCalculadoraRtc/1.0");
                    string json = await client.GetStringAsync(apiUrl).ConfigureAwait(false);
                    Match match = Regex.Match(json, "\"sha\"\\s*:\\s*\"([0-9a-fA-F]{40})\"");
                    if (match.Success)
                    {
                        return match.Groups[1].Value;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("Nao foi possivel consultar commit remoto via GitHub API: " + ex.Message);
            }

            return null;
        }

        private static bool IsGitAvailable()
        {
            try
            {
                ProcessResult res = ProcessRunner.Run("git", "--version", timeoutMs: 10000);
                return res.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private static string GetGitHeadSha(string projectDir)
        {
            return GetGitRefSha(projectDir, "HEAD");
        }

        private static string GetGitRefSha(string projectDir, string refName)
        {
            ProcessResult res = ProcessRunner.Run("git", "rev-parse " + refName, projectDir, timeoutMs: 10000);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                return res.StdOut.Trim();
            }
            return null;
        }

        private static void CopyDirectoryPreserveDbAndTarget(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(subDir);
                if (string.Equals(name, "target", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                CopyDirectoryPreserveDbAndTarget(subDir, Path.Combine(destDir, name));
            }
        }

        private static string ShortSha(string sha)
        {
            if (string.IsNullOrWhiteSpace(sha)) return "(nenhum)";
            return sha.Length > 7 ? sha.Substring(0, 7) : sha;
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }
}
