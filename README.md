# InstallCalculadoraRtc

Solucao em **C# (.NET Framework 4.6.2)** para instalar o **OpenJDK 25**, baixar e compilar os projetos oficiais da Receita Federal da Calculadora da Reforma Tributaria do Consumo (**Regime Regular** e **Simples Nacional**), hospeda-los como **Servico do Windows** e verificar diariamente alteracoes nas tabelas.

## Repositorios gerenciados

- `https://github.com/ReceitaFederal/calculadora-rtc-regime-regular` (porta padrao `8081`, perfil `offline`)
- `https://github.com/ReceitaFederal/calculadora-rtc-simples-nacional` (porta padrao `8082`, perfil `offline`)

## Estrutura da Solucao

- **`InstallCalculadoraRtc.Core`** (`ClassLibrary`, `net462`): Configuracao (`config.json`), logger em arquivo, executor de processos, instalador do OpenJDK 25 (Adoptium Temurin), downloader Git/ZIP, compilador Flyway + Maven Wrapper, supervisor de processos Java, verificador diario de tabelas e gerenciador de Servico Windows.
- **`InstallCalculadoraRtc.Service`** (`Exe`, `net462`): Servico do Windows (`CalculadoraRtcService`) que mantem ambos os `.jar` em execucao com reinicio automatico e agenda a verificacao diaria de alteracoes nas tabelas (`flyway/` / `.sql` / `.csv`). Tambem suporta execucao via `--console` para depuracao.
- **`InstallCalculadoraRtc`** (`Exe`, `net462`): Aplicativo de console com menu interativo e suporte a linha de comando para orquestrar instalacao, build, servico Windows e verificacao manual.

## Requisitos

- Windows com **.NET Framework 4.6.2** ou superior
- Acesso a internet (para download do OpenJDK 25, repositorios GitHub e dependencias Maven na primeira compilacao)
- Privilegios de **Administrador** para instalar/iniciar/parar/desinstalar o Servico do Windows
- `git` instalado no `PATH` (opcional; caso nao exista, o instalador baixa automaticamente via ZIP HTTPS do GitHub)

## Como compilar a solucao

Via .NET SDK CLI (no **Prompt de Comando** ou **PowerShell**):

```powershell
dotnet build C:\Projects\InstallCalculadoraRtc\InstallCalculadoraRtc.sln -c Release
```

Ou abra `InstallCalculadoraRtc.sln` diretamente no **Visual Studio 2022**.

## Como usar

Execute `InstallCalculadoraRtc.exe` como **Administrador** para abrir o menu interativo, ou utilize os comandos abaixo:

```powershell
# Instalacao completa (OpenJDK 25 + Download + Flyway/Maven Build + Servico Windows)
InstallCalculadoraRtc.exe --install-all

# Etapas individuais
InstallCalculadoraRtc.exe --install-jdk
InstallCalculadoraRtc.exe --download
InstallCalculadoraRtc.exe --build
InstallCalculadoraRtc.exe --install-service
InstallCalculadoraRtc.exe --uninstall-service

# Verificar imediatamente se houve alteracao nas tabelas
InstallCalculadoraRtc.exe --check-tables

# Exibir status atual da instalacao e do servico
InstallCalculadoraRtc.exe --status

# Opcional: alterar o diretorio base (padrao: C:\CalculadoraRtc)
InstallCalculadoraRtc.exe --install-all --base-dir D:\CalculadoraRtc
```

## Diretorios gerados em `C:\CalculadoraRtc`

- `C:\CalculadoraRtc\config.json` — configuracoes gerais, portas (`Port` e `ManagementPort`, que podem ser alteradas diretamente neste arquivo `.json`), SHA dos commits e hash das tabelas
- `C:\CalculadoraRtc\jdk\` — instalacao local do OpenJDK 25
- `C:\CalculadoraRtc\repos\` — clones locais dos dois repositorios e seus bancos SQLite (`calculadora\db\calculadora-pro.db`) e `.jar` em `target\`
- `C:\CalculadoraRtc\service\` — binarios do `InstallCalculadoraRtc.Service.exe` registrados no Windows Services
- `C:\CalculadoraRtc\logs\` — logs do instalador, do servico Windows e dos dois processos Java (`RegimeRegular-*.log` e `SimplesNacional-*.log`)

## Rotina diaria de verificacao de tabelas

O servico `CalculadoraRtcService` verifica a cada 30 minutos se ja e hora da checagem diaria (padrao: `03:00` horario local ou intervalo minimo de `24h` desde a ultima verificacao). Quando encontra alteracoes nos arquivos de tabelas/migracoes (`flyway/`, `tabelas/`, `.sql`, `.csv`) ou no codigo-fonte:

1. Para o processo Java afetado para liberar o arquivo SQLite (`calculadora-pro.db`) e o `.jar`.
2. Atualiza o repositorio e reaplica as migracoes Flyway + build Maven (`mvnw.cmd clean package -DskipTests`).
3. Sincroniza o banco SQLite para o Simples Nacional caso necessario.
4. Reinicia automaticamente a API Java correspondente.
