using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace InstallCalculadoraRtc.Core.Config
{
    [DataContract]
    public class ProjectConfig
    {
        [DataMember]
        public string Name { get; set; }

        [DataMember]
        public string RepoUrl { get; set; }

        [DataMember]
        public string Branch { get; set; }

        [DataMember]
        public string FolderName { get; set; }

        [DataMember]
        public int Port { get; set; }

        [DataMember]
        public int ManagementPort { get; set; }

        [DataMember]
        public string SpringProfile { get; set; }

        [DataMember]
        public string FlywayConfigRelativePath { get; set; }

        [DataMember]
        public string DbRelativePath { get; set; }

        [DataMember]
        public string JarRelativePath { get; set; }

        [DataMember]
        public string LastCommitSha { get; set; }

        [DataMember]
        public string LastFlywayHash { get; set; }

        public string GetProjectDirectory(string baseInstallDirectory)
        {
            return Path.Combine(baseInstallDirectory, "repos", FolderName);
        }

        public string GetDbFullPath(string baseInstallDirectory)
        {
            if (string.IsNullOrWhiteSpace(DbRelativePath))
            {
                return null;
            }
            return Path.Combine(GetProjectDirectory(baseInstallDirectory), DbRelativePath);
        }

        public string GetJarFullPath(string baseInstallDirectory)
        {
            if (string.IsNullOrWhiteSpace(JarRelativePath))
            {
                return null;
            }
            return Path.Combine(GetProjectDirectory(baseInstallDirectory), JarRelativePath);
        }
    }

    [DataContract]
    public class RtcConfig
    {
        [DataMember]
        public string BaseInstallDirectory { get; set; }

        [DataMember]
        public int OpenJdkVersion { get; set; }

        [DataMember]
        public string OpenJdkDownloadUrl { get; set; }

        [DataMember]
        public string JavaHome { get; set; }

        [DataMember]
        public string ServiceName { get; set; }

        [DataMember]
        public string ServiceDisplayName { get; set; }

        [DataMember]
        public string ServiceDescription { get; set; }

        [DataMember]
        public int TableCheckIntervalHours { get; set; }

        [DataMember]
        public int TableCheckHourOfDay { get; set; }

        [DataMember]
        public string LastTableCheckUtc { get; set; }

        [DataMember]
        public ProjectConfig RegimeRegular { get; set; }

        [DataMember]
        public ProjectConfig SimplesNacional { get; set; }

        public static RtcConfig CreateDefault(string baseDirectory = null)
        {
            string baseDir = string.IsNullOrWhiteSpace(baseDirectory)
                ? @"C:\CalculadoraRtc"
                : baseDirectory.TrimEnd('\\', '/');

            return new RtcConfig
            {
                BaseInstallDirectory = baseDir,
                OpenJdkVersion = 25,
                OpenJdkDownloadUrl = "https://api.adoptium.net/v3/binary/latest/25/ga/windows/x64/jdk/hotspot/normal/eclipse",
                JavaHome = null,
                ServiceName = "CalculadoraRtcService",
                ServiceDisplayName = "Calculadora RTC - Receita Federal",
                ServiceDescription = "Hospeda as APIs Calculadora RTC (Regime Regular e Simples Nacional) e verifica atualizacoes diarias nas tabelas.",
                TableCheckIntervalHours = 24,
                TableCheckHourOfDay = 3,
                LastTableCheckUtc = null,
                RegimeRegular = new ProjectConfig
                {
                    Name = "RegimeRegular",
                    RepoUrl = "https://github.com/ReceitaFederal/calculadora-rtc-regime-regular",
                    Branch = "main",
                    FolderName = "calculadora-rtc-regime-regular",
                    Port = 8081,
                    ManagementPort = 9102,
                    SpringProfile = "offline",
                    FlywayConfigRelativePath = @"flyway\flyway-pro.conf",
                    DbRelativePath = @"calculadora\db\calculadora-pro.db",
                    JarRelativePath = null,
                    LastCommitSha = null,
                    LastFlywayHash = null
                },
                SimplesNacional = new ProjectConfig
                {
                    Name = "SimplesNacional",
                    RepoUrl = "https://github.com/ReceitaFederal/calculadora-rtc-simples-nacional",
                    Branch = "main",
                    FolderName = "calculadora-rtc-simples-nacional",
                    Port = 8082,
                    ManagementPort = 9103,
                    SpringProfile = "offline",
                    FlywayConfigRelativePath = @"flyway\flyway-pro.conf",
                    DbRelativePath = @"calculadora\db\calculadora-pro.db",
                    JarRelativePath = null,
                    LastCommitSha = null,
                    LastFlywayHash = null
                }
            };
        }

        public static string GetDefaultConfigPath(string baseInstallDirectory = null)
        {
            string baseDir = string.IsNullOrWhiteSpace(baseInstallDirectory)
                ? @"C:\CalculadoraRtc"
                : baseInstallDirectory.TrimEnd('\\', '/');
            return Path.Combine(baseDir, "config.json");
        }

        public static RtcConfig Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                string dir = string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(path);
                return CreateDefault(dir);
            }

            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RtcConfig));
            using (FileStream fs = File.OpenRead(path))
            {
                RtcConfig loaded = (RtcConfig)serializer.ReadObject(fs);
                if (loaded == null)
                {
                    return CreateDefault(Path.GetDirectoryName(path));
                }
                EnsureDefaults(loaded, Path.GetDirectoryName(path));
                return loaded;
            }
        }

        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RtcConfig));
            using (MemoryStream ms = new MemoryStream())
            {
                using (System.Xml.XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(
                    ms, Encoding.UTF8, true, true, "  "))
                {
                    serializer.WriteObject(writer, this);
                    writer.Flush();
                }

                string json = Encoding.UTF8.GetString(ms.ToArray());
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
        }

        private static void EnsureDefaults(RtcConfig config, string baseDir)
        {
            RtcConfig defaults = CreateDefault(string.IsNullOrWhiteSpace(config.BaseInstallDirectory) ? baseDir : config.BaseInstallDirectory);
            if (string.IsNullOrWhiteSpace(config.BaseInstallDirectory)) config.BaseInstallDirectory = defaults.BaseInstallDirectory;
            if (config.OpenJdkVersion <= 0) config.OpenJdkVersion = defaults.OpenJdkVersion;
            if (string.IsNullOrWhiteSpace(config.OpenJdkDownloadUrl)) config.OpenJdkDownloadUrl = defaults.OpenJdkDownloadUrl;
            if (string.IsNullOrWhiteSpace(config.ServiceName)) config.ServiceName = defaults.ServiceName;
            if (string.IsNullOrWhiteSpace(config.ServiceDisplayName)) config.ServiceDisplayName = defaults.ServiceDisplayName;
            if (string.IsNullOrWhiteSpace(config.ServiceDescription)) config.ServiceDescription = defaults.ServiceDescription;
            if (config.TableCheckIntervalHours <= 0) config.TableCheckIntervalHours = defaults.TableCheckIntervalHours;
            if (config.TableCheckHourOfDay < 0 || config.TableCheckHourOfDay > 23) config.TableCheckHourOfDay = defaults.TableCheckHourOfDay;
            if (config.RegimeRegular == null) config.RegimeRegular = defaults.RegimeRegular;
            if (config.SimplesNacional == null) config.SimplesNacional = defaults.SimplesNacional;
        }
    }
}
