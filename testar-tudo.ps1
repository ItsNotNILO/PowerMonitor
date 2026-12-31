# TESTE GERAL do PowerMonitor. Compila tudo, roda todos os autotestes, abre o painel em modo de teste e gera um
# RELATORIO em texto (relatorio-teste-AAAAMMDD-HHMMSS.txt, na mesma pasta) para voce enviar para analise.
# Leva de 4 a 6 minutos. Rode no terminal como administrador:  .\testar-tudo.cmd
# Opcao: .\testar-tudo.cmd -SemWinD   (nao simula o atalho Win+D; com ele a tela pisca por uns segundos)
param([switch]$SemWinD)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Set-Location $PSScriptRoot

$inicio = Get-Date
$relatorio = Join-Path $PSScriptRoot ("relatorio-teste-{0}.txt" -f $inicio.ToString('yyyyMMdd-HHmmss'))
$corpo = New-Object System.Collections.Generic.List[string]
$resultados = New-Object System.Collections.Generic.List[object]
$secao = ''
$cli = 'src\PowerMonitor.Cli'
$desk = 'src\PowerMonitor.Desktop'
$exe = Join-Path $PSScriptRoot 'src\PowerMonitor.Desktop\bin\Release\net10.0-windows\PowerMonitor.exe'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("pm-teste-{0}" -f $inicio.ToString('yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $tmp -Force | Out-Null
$ci = [Globalization.CultureInfo]::InvariantCulture

function Secao([string]$titulo) {
    $script:secao = $titulo
    Write-Host ("`n=== {0} ===" -f $titulo) -ForegroundColor Cyan
    $script:corpo.Add('')
    $script:corpo.Add("=== $titulo ===")
}
function Info([string]$texto) {
    Write-Host ("  {0}" -f $texto) -ForegroundColor DarkGray
    $script:corpo.Add("  INFO  $texto")
}
function Check([string]$nome, [bool]$ok, [string]$detalhe = '') {
    $script:resultados.Add([pscustomobject]@{ Secao = $script:secao; Nome = $nome; Ok = $ok; Detalhe = $detalhe })
    if ($ok) { $tag = '[ OK ]'; $cor = 'Green' } else { $tag = '[FALHA]'; $cor = 'Red' }
    $texto = ("{0} {1} {2}" -f $tag, $nome, $detalhe).TrimEnd()
    Write-Host $texto -ForegroundColor $cor
    $script:corpo.Add("  $texto")
}
function Saida([string]$titulo, [string]$texto, [int]$max = 3500) {
    $t = if ($null -eq $texto) { '' } else { $texto.Trim() }
    if ($t.Length -gt $max) { $t = $t.Substring(0, $max) + "`n... (cortado)" }
    $script:corpo.Add("  --- saida bruta: $titulo ---")
    foreach ($l in ($t -split "`r?`n")) { $script:corpo.Add("  | $l") }
    $script:corpo.Add('  --- fim ---')
}
function ExecutarCli([string[]]$argumentos) {
    return (& dotnet run --project $cli -c Release --no-build -- @argumentos 2>&1 | Out-String)
}
function ParaDouble([string]$texto) { return [double]::Parse($texto.Replace(',', '.'), $ci) }
function LerRaw([string]$texto) {
    $linha = ($texto -split "`r?`n" | Where-Object { $_ -like 'RAW|*' } | Select-Object -First 1)
    $h = @{}
    if ($linha) { foreach ($par in ($linha -split '\|' | Select-Object -Skip 1)) { $kv = $par -split '=', 2; $h[$kv[0]] = $kv[1] } }
    return $h
}
function RodarAutoteste([string]$comando, [string]$rotulo) {
    $t0 = Get-Date
    $out = ExecutarCli @($comando)
    $seg = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
    $falhou = $false
    foreach ($l in ($out -split "`r?`n")) {
        if ($l.StartsWith('OK ')) { Check $l.Substring(3) $true }
        elseif ($l.StartsWith('FAIL ')) { Check $l.Substring(5) $false; $falhou = $true }
        elseif ($l.StartsWith('ERRO')) { Info $l }
    }
    $terminou = $out -match 'RESULTADO: TUDO OK'
    Check ("$rotulo terminou sem falhas ($seg s)") ([bool]$terminou)
    if ($falhou -or -not $terminou) { Saida $rotulo $out 6000 }
}
function MostrarErrosDeCompilacao([string]$texto) {
    $erros = @($texto -split "`n" | Where-Object { $_ -match 'error ' } | ForEach-Object { $_.Trim() } | Select-Object -Unique)
    if ($erros.Count -eq 0) { Saida 'compilacao' $texto 4000 } else { Saida 'erros de compilacao' (($erros | Select-Object -First 25) -join "`n") 6000 }
}

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

# ------------------------------------------------------------------ 1. AMBIENTE
Secao '1. AMBIENTE'
try {
    $os = Get-CimInstance Win32_OperatingSystem
    Info ("Windows: {0}, versao {1}, build {2}, {3}" -f $os.Caption, $os.Version, $os.BuildNumber, $os.OSArchitecture)
    $build = [int]$os.BuildNumber
    if ($build -ge 22000) { Info 'Barra de titulo: Windows 11, usa as cores exatas do tema' }
    elseif ($build -ge 19041) { Info 'Barra de titulo: Windows 10 recente, so alterna escuro/claro' }
    else { Info 'Barra de titulo: Windows antigo, sem suporte a barra escura' }
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    Info ("CPU: {0} ({1} nucleos, {2} threads)" -f $cpu.Name.Trim(), $cpu.NumberOfCores, $cpu.NumberOfLogicalProcessors)
    $gpus = (Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name }) -join '; '
    Info ("Video: {0}" -f $gpus)
    Info ("Memoria: {0:0.0} GB" -f ($os.TotalVisibleMemorySize / 1MB))
} catch { Info ("Nao consegui ler os dados do sistema: " + $_.Exception.Message) }
Info ("PowerShell: {0}; cultura {1}; idioma {2}" -f $PSVersionTable.PSVersion, (Get-Culture).Name, (Get-UICulture).Name)
$dotnetVersao = (& dotnet --version 2>&1 | Out-String).Trim()
Info (".NET SDK: " + $dotnetVersao)
$runtimes = (& dotnet --list-runtimes 2>&1 | Out-String)
Check '.NET 10 Desktop Runtime instalado' ($runtimes -match 'Microsoft\.WindowsDesktop\.App 10\.')
Check 'Terminal como administrador' $admin
try {
    $p = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -ErrorAction Stop
    Info ("Tema do Windows: aplicativos={0} sistema={1} (1 = claro, 0 = escuro)" -f $p.AppsUseLightTheme, $p.SystemUsesLightTheme)
} catch { Info 'Tema do Windows: nao consegui ler' }
try {
    Add-Type -AssemblyName System.Windows.Forms
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    Info ("Tela principal: {0}x{1}; telas: {2}" -f $b.Width, $b.Height, [System.Windows.Forms.Screen]::AllScreens.Count)
} catch { }
Info ("Pasta do projeto: " + $PSScriptRoot)
$livre = [math]::Round((Get-PSDrive -Name ($PSScriptRoot.Substring(0, 1)) -ErrorAction SilentlyContinue).Free / 1GB, 1)
Info ("Espaco livre no disco do projeto: $livre GB")

$abertos = @(Get-Process -Name 'PowerMonitor' -ErrorAction SilentlyContinue)
$reabrir = $null
if ($abertos.Count -gt 0) {
    try { $reabrir = $abertos[0].Path } catch { }
    Info ("PowerMonitor estava aberto: {0}" -f $reabrir)
}
$tarefaXml = (& schtasks /Query /TN PowerMonitor /XML 2>&1 | Out-String)
if ($tarefaXml -match '<Command>(.*?)</Command>') {
    $cmd = $Matches[1]
    Info ("Tarefa 'Iniciar com o Windows' aponta para: " + $cmd)
    Check "Tarefa de inicio nao aponta para pasta de compilacao" (-not ($cmd -match '\\bin\\(Release|Debug)\\')) $cmd
} else { Info "Tarefa 'Iniciar com o Windows': nao existe" }
$bd = Join-Path $env:LOCALAPPDATA 'PowerMonitor\powermonitor.db'
if (Test-Path $bd) { Info ("Banco real: {0:0.0} KB, ultima gravacao {1}" -f ((Get-Item $bd).Length / 1KB), (Get-Item $bd).LastWriteTime) } else { Info 'Banco real: ainda nao existe' }

if ($abertos.Count -gt 0) {
    Write-Host 'O PowerMonitor esta aberto e trava a compilacao. Vou fecha-lo e reabrir no final (perde no maximo o ultimo minuto de medicao).' -ForegroundColor Yellow
    foreach ($proc in $abertos) { try { $proc.Kill(); $null = $proc.WaitForExit(5000) } catch { } }
    Start-Sleep -Seconds 2
}

# ------------------------------------------------------------------ 2. COMPILACAO
Secao '2. COMPILACAO'
$tCompilacao = Get-Date
$bDesk = & dotnet build $desk -c Release 2>&1 | Out-String
$codDesk = $LASTEXITCODE
Check 'Compilacao do painel (e dos projetos que ele usa)' ($codDesk -eq 0)
$bCli = & dotnet build $cli -c Release 2>&1 | Out-String
$codCli = $LASTEXITCODE
Check 'Compilacao do programa de linha de comando' ($codCli -eq 0)
$bSln = & dotnet build 'PowerMonitor.sln' -c Release 2>&1 | Out-String
$codSln = $LASTEXITCODE
Check 'Compilacao pela solucao (PowerMonitor.sln, todos os projetos)' ($codSln -eq 0)
Info ("Tempo de compilacao: {0:0} s" -f ((Get-Date) - $tCompilacao).TotalSeconds)
$avisos = @(($bDesk + "`n" + $bCli) -split "`n" | Where-Object { $_ -match 'warning [A-Z]+\d+' } |
    ForEach-Object { ($_ -replace '^\s*', '' -replace '\s*\[[^\]]*\]\s*$', '').Trim() } | Select-Object -Unique)
Info ("Avisos de compilacao (unicos): {0}" -f $avisos.Count)
foreach ($a in ($avisos | Select-Object -First 80)) { $corpo.Add("    AVISO  $a") }
if ($codDesk -ne 0) { MostrarErrosDeCompilacao $bDesk }
if ($codCli -ne 0) { MostrarErrosDeCompilacao $bCli }
if ($codSln -ne 0) { MostrarErrosDeCompilacao $bSln }
$compilou = ($codDesk -eq 0) -and ($codCli -eq 0)
if ($compilou) { Info ("Executavel gerado em {0}" -f (Get-Item $exe).LastWriteTime) }

if ($compilou) {
    # -------------------------------------------------------------- 3. ARQUIVOS E ICONE
    Secao '3. ARQUIVOS DO PROJETO'
    foreach ($f in @('PowerMonitor.sln', 'gerar-instalador.ps1', 'gerar-instalador.cmd', 'installer\PowerMonitor.iss', 'data\cpus_amd.json', 'data\cpus_extras.json', 'data\cpus_intel.json', 'data\cpus_intel.csv', 'src\PowerMonitor.Desktop\Assets\PowerMonitor_Escuro.ico', 'src\PowerMonitor.Desktop\Assets\PowerMonitor_Claro.ico', 'src\PowerMonitor.Desktop\Assets\logo-dark.png', 'src\PowerMonitor.Desktop\Assets\logo-light.png')) {
        Check ("Arquivo presente: $f") (Test-Path (Join-Path $PSScriptRoot $f))
    }
    try {
        Add-Type -AssemblyName System.Drawing
        $icone = [System.Drawing.Icon]::ExtractAssociatedIcon($exe)
        $bmp = $icone.ToBitmap()
        $neon = 0
        for ($x = 0; $x -lt $bmp.Width; $x++) { for ($y = 0; $y -lt $bmp.Height; $y++) { $px = $bmp.GetPixel($x, $y); if ($px.G -gt 170 -and $px.R -lt 100) { $neon++ } } }
        Check 'Executavel usa o icone do PowerMonitor' ($neon -ge 25) ("($neon pixels verde/ciano)")
    } catch { Check 'Executavel usa o icone do PowerMonitor' $false $_.Exception.Message }
    $tabela = ExecutarCli @('--cpu', 'AMD Ryzen 5 3500X 6-Core Processor')
    Check 'Tabela de CPUs: Ryzen 5 3500X = 65 W' ($tabela -match 'TDP 65 W') ($tabela.Trim() -replace "`r?`n", ' | ')
    $tabelaIntel = ExecutarCli @('--cpu', 'Intel(R) Core(TM) i5-4570 CPU @ 3.20GHz')
    Check 'Tabela de CPUs: Intel Core i5-4570 = 84 W' ($tabelaIntel -match 'TDP 84 W') ($tabelaIntel.Trim() -replace "`r?`n", ' | ')
    $casosCpu = @(
        @('Xeon E5-2680 v4 = 120 W', 'Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz', 'TDP 120 W'),
        @('Xeon E5-2670 v1 (Windows escreve "E5-2670 0") = 115 W', 'Intel(R) Xeon(R) CPU E5-2670 0 @ 2.60GHz', 'TDP 115 W'),
        @('Xeon E5-2666 v3 = 135 W', 'Intel(R) Xeon(R) CPU E5-2666 v3 @ 2.90GHz', 'TDP 135 W'),
        @('Xeon X5670 = 95 W', 'Intel(R) Xeon(R) CPU X5670 @ 2.93GHz', 'TDP 95 W'),
        @('Xeon E3-1230 v2 = 69 W', 'Intel(R) Xeon(R) CPU E3-1230 V2 @ 3.30GHz', 'TDP 69 W'),
        @('Xeon W-2133 = 140 W', 'Intel(R) Xeon(R) W-2133 CPU @ 3.60GHz', 'TDP 140 W'),
        @('Xeon W-1290 = 80 W (conferido no ARK; 125 W era do W-1290P)', 'Intel(R) Xeon(R) W-1290 CPU @ 3.20GHz', 'TDP 80 W'),
        @('Xeon E5450 = 80 W (conferido no ARK; 120 W era do X5450)', 'Intel(R) Xeon(R) CPU E5450 @ 3.00GHz', 'TDP 80 W'),
        @('Xeon E3-1245 v6 = 73 W (conferido no ARK)', 'Intel(R) Xeon(R) CPU E3-1245 v6 @ 3.70GHz', 'TDP 73 W'),
        @('Intel 11a geracao (prefixo "11th Gen") i5-11400 = 65 W', '11th Gen Intel(R) Core(TM) i5-11400 @ 2.60GHz', 'TDP 65 W'),
        @('Intel 13a geracao (prefixo "13th Gen") i7-13700K = 125 W', '13th Gen Intel(R) Core(TM) i7-13700K', 'TDP 125 W'),
        @('Pentium Gold G7400T = 35 W', 'Intel(R) Pentium(R) Gold G7400T', 'TDP 35 W'),
        @('Celeron G3900 = 51 W', 'Intel(R) Celeron(R) CPU G3900 @ 2.80GHz', 'TDP 51 W'),
        @('Notebook i5-1135G7 = 15 W (conferido no ARK; 28 W e o cTDP-up)', '11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz', 'TDP 15 W'),
        @('Ryzen AI Max+ PRO 495 (nome do Windows com espaco) = 55 W', 'AMD RYZEN AI MAX+ PRO 495 w/ Radeon 8060S', 'TDP 55 W'),
        @('Notebook Ryzen 7 7840HS = 35 W (TDP padrao, nao o ponto medio da faixa)', 'AMD Ryzen 7 7840HS with Radeon 780M Graphics', 'TDP 35 W'),
        @('Notebook Ryzen 5 6600U = 15 W', 'AMD Ryzen 5 6600U with Radeon Graphics', 'TDP 15 W'),
        @('Notebook Core Ultra 7 265H = 28 W (conferido no ARK)', 'Intel(R) Core(TM) Ultra 7 265H', 'TDP 28 W'),
        @('Notebook Core Ultra 9 288V = 30 W (conferido no ARK)', 'Intel(R) Core(TM) Ultra 9 288V', 'TDP 30 W'),
        @('Notebook Core Ultra 7 255H = 28 W', 'Intel(R) Core(TM) Ultra 7 255H', 'TDP 28 W'),
        @('Notebook i9-14900HX = 55 W', 'Intel(R) Core(TM) i9-14900HX', 'TDP 55 W'),
        @('Notebook Core Ultra 5 235U = 15 W', 'Intel(R) Core(TM) Ultra 5 235U', 'TDP 15 W'),
        @('1a geracao: i7 CPU M 620 = 35 W (grafia do Windows, alias)', 'Intel(R) Core(TM) i7 CPU M 620 @ 2.67GHz', 'TDP 35 W'),
        @('1a geracao: i5 CPU 750 = 95 W (grafia do Windows, sem hifen)', 'Intel(R) Core(TM) i5 CPU 750 @ 2.67GHz', 'TDP 95 W'),
        @('Core i3-12100F = 58 W (o sem F sao 60 W)', 'Intel(R) Core(TM) i3-12100F CPU @ 3.30GHz', 'TDP 58 W'),
        @('Ryzen 3 PRO 7335U = 28 W (era 15 W; 15 W era do 7330U)', 'AMD Ryzen 3 PRO 7335U with Radeon 660M Graphics', 'TDP 28 W'),
        @('Ryzen 5 PRO 7545U = 28 W (era 22,5 W; 22,5 era o meio da faixa cTDP)', 'AMD Ryzen 5 PRO 7545U with Radeon 760M Graphics', 'TDP 28 W'),
        @('Ryzen 7 4800HS = 35 W (era 45 W; 45 W era do 4800H)', 'AMD Ryzen 7 4800HS with Radeon Graphics', 'TDP 35 W'),
        @('Ryzen 9 4900H = 45 W (era 35 W; 35 W era o piso do cTDP)', 'AMD Ryzen 9 4900H with Radeon Graphics', 'TDP 45 W'),
        @('Ryzen 7 8695G = 65 W (novo na 13.13)', 'AMD Ryzen 7 8695G with Radeon 780M Graphics', 'TDP 65 W'),
        @('Ryzen 5 8495GE = 35 W (novo na 13.13)', 'AMD Ryzen 5 8495GE with Radeon 780M Graphics', 'TDP 35 W'),
        @('Ryzen 7 PRO 8695GE = 35 W (novo na 13.13)', 'AMD Ryzen 7 PRO 8695GE with Radeon 780M Graphics', 'TDP 35 W'),
        @('Ryzen 5 4600HS = 35 W (novo na 13.13)', 'AMD Ryzen 5 4600HS with Radeon Graphics', 'TDP 35 W'),
        @('Ryzen 7 7735H = 35 W (novo na 13.13)', 'AMD Ryzen 7 7735H with Radeon 680M Graphics', 'TDP 35 W'),
        @('Ryzen 7 8745H = 45 W (novo na 13.13)', 'AMD Ryzen 7 8745H with Radeon 780M Graphics', 'TDP 45 W'),
        @('Ryzen AI 7 H 450 = 28 W (novo na 13.13)', 'AMD Ryzen AI 7 H 450', 'TDP 28 W'),
        @('Ryzen AI 5 H 430 = 28 W (novo na 13.13)', 'AMD Ryzen AI 5 H 430', 'TDP 28 W'),
        @('Ryzen 5 216 = 28 W (conferido na AMD; 35 W era do irmao 217)', 'AMD Ryzen 5 216 with Radeon 760M Graphics', 'TDP 28 W'),
        @('Ryzen AI 9 H PRO 465 = 28 W (novo na 13.13)', 'AMD Ryzen AI 9 H PRO 465', 'TDP 28 W')
    )
    foreach ($caso in $casosCpu) {
        $saidaCpu = ExecutarCli @('--cpu', $caso[1])
        Check ('Tabela de CPUs: ' + $caso[0]) ($saidaCpu -match $caso[2]) ($saidaCpu.Trim() -replace "`r?`n", ' | ')
    }

    # -------------------------------------------------------------- 4. AUTOTESTES
    Secao '4. AUTOTESTES DO NUCLEO (CLI)'
    $ciclos = @(
        @('--selftest-cycle', '2026-11-11', '12', '11', 'CYCLE', '2026-10-12..2026-11-11'),
        @('--selftest-cycle', '2026-11-12', '12', '11', 'CYCLE', '2026-11-12..2026-12-11'),
        @('--selftest-cycle', '2026-12-31', '12', '11', 'CYCLE', '2026-12-12..2027-01-11'),
        @('--selftest-cycle', '2027-02-11', '12', '11', 'CYCLE', '2027-01-12..2027-02-11'),
        @('--selftest-cycle', '2027-02-15', '1', '31', 'CYCLE', '2027-02-01..2027-02-28'),
        @('--selftest-reading', '2026-11-05', '2026-10-20', '2026-11-17', 'READ', '2026-10-21..2026-11-17 (28 dias) est=0'),
        @('--selftest-reading', '2026-11-18', '2026-10-20', '2026-11-17', 'READ', '2026-11-18..2026-12-17 (30 dias) est=1'),
        @('--selftest-reading', '2027-01-20', '2026-10-20', '2026-11-17', 'READ', '2027-01-17..2027-02-15 (30 dias) est=1')
    )
    foreach ($c in $ciclos) {
        $o = ExecutarCli @($c[0], $c[1], $c[2], $c[3])
        Check ("{0} {1} ({2} / {3})" -f $c[4], $c[1], $c[2], $c[3]) ($o.Contains($c[5])) ("esperado " + $c[5])
    }
    foreach ($p in @(@('650', 'bronze', '67.5', '77.2'), @('650', 'bronze', '148.6', '82.3'), @('650', 'gold', '325', '90.0'), @('650', 'titanium', '65', '90.0'))) {
        $o = ExecutarCli @('--selftest-psu', $p[0], $p[1], $p[2])
        $m = [regex]::Match($o, 'PSU eff=([\d.]+)')
        Check ("Curva da fonte {0} W {1} a {2} W: {3}%" -f $p[0], $p[1], $p[2], $p[3]) ($m.Success -and ([math]::Abs([double]::Parse($m.Groups[1].Value, $ci) - [double]::Parse($p[3], $ci)) -lt 0.06))
    }
    foreach ($b in @(@('green', '1', '1.0201', '0.00000'), @('yellow', '1', '1.0445', '0.01885'), @('red', '1', '1.0780', '0.04463'), @('red', '2', '1.1222', '0.07877'))) {
        $o = ExecutarCli @('--selftest-flag', '0.7867', '18', '5.95', $b[0], $b[1])
        $m = [regex]::Match($o, 'FLAG rate=([\d.]+) flag=([\d.]+)')
        Check ("Bandeira {0} patamar {1}: kWh = {2}" -f $b[0], $b[1], $b[2]) ($m.Success -and $m.Groups[1].Value -eq $b[2] -and $m.Groups[2].Value -eq $b[3])
    }
    $simBandeiras = @(
        @('Simulacao por bandeira (verde, amarela, vermelha 1) com 200 kWh', @('--selftest-flagsim', '0.7867', '18', '5.95', '200'), 'FLAGSIM green=1.0201/204.02 yellow=1.0445/208.91 red=1.0780/215.59'),
        @('Simulacao por bandeira, vermelha no patamar 2', @('--selftest-flagsim', '0.7867', '18', '5.95', '200', '2'), 'red=1.1222/224.44'),
        @('Simulacao por bandeira sem tarifa: nenhuma', @('--selftest-flagsim', '0', '18', '5.95', '200'), 'FLAGSIM nenhuma'),
        @('Simulacao por bandeira sem consumo projetado: nenhuma', @('--selftest-flagsim', '0.7867', '18', '5.95', '0'), 'FLAGSIM nenhuma'),
        @('Ciclo anterior sem ciclo guardado: mesmo tamanho do atual', @('--selftest-prevcycle', '2026-11-05', '2026-10-20', '2026-11-17'), 'PREV 2026-09-23..2026-10-20 (28 dias)'),
        @('Ciclo anterior com ciclo guardado: usa o guardado', @('--selftest-prevcycle', '2026-11-05', '2026-10-20', '2026-11-17', '2026-09-20', '2026-10-20'), 'PREV 2026-09-20..2026-10-20 (31 dias)'),
        @('Variacao percentual: 120 sobre 100 = +20', @('--selftest-percent', '120', '100'), 'PCT 20.0'),
        @('Variacao percentual: 80 sobre 100 = -20', @('--selftest-percent', '80', '100'), 'PCT -20.0'),
        @('Variacao percentual sem base: nenhuma', @('--selftest-percent', '50', '0'), 'PCT none')
    )
    foreach ($sim in $simBandeiras) {
        $o = ExecutarCli $sim[1]
        Check $sim[0] ($o.Contains($sim[2])) ('esperado ' + $sim[2] + ' | veio ' + $o.Trim())
    }
    Secao '4b. TOMADAS: LEITURA, DESCOBERTA E ESTIMADO/MEDIDO (tomadas de mentira) + SEGURANCA DA TAPO 13.26 (IP PRIVADO, PROTOCOLO ANTIGO SO COM PERMISSAO)'
    RodarAutoteste '--selftest-plug' 'Autoteste das tomadas'
    Secao '4c. VARIAS TOMADAS: TOTAL, QUEDA, RESERVA E MIGRACAO DO BANCO'
    RodarAutoteste '--selftest-multiplug' 'Autoteste de varias tomadas'
    Secao '4d. FUNCAO DA TOMADA: PC MEDIDO OU ESTIMADO + OUTROS APARELHOS, TROCA DE FUNCAO E CONSUMO POR FONTE'
    RodarAutoteste '--selftest-roles' 'Autoteste da funcao da tomada'
    Secao '4e. DIAGNOSTICO DO HISTORICO DA TOMADA (PEDIDOS, LEITURA DAS RESPOSTAS E BIBLIOTECA TAPO)'
    RodarAutoteste '--selftest-history' 'Autoteste do diagnostico do historico'
    Secao '4f. RECUPERACAO DO HISTORICO DA TOMADA (13.25: DETECTAR SEM GRAVAR, 7 DIAS POR HORA, 3 MESES POR DIA, SEM DUPLICAR, CONSENTIMENTO)'
    RodarAutoteste '--selftest-recovery' 'Autoteste da recuperacao do historico'
    Secao '4g. FONTES DO PAINEL: TOMADA FIXADA/OCULTA, SITUACAO DO DIA, ABAS, FILTRO E ORDEM DOS BOTOES'
    RodarAutoteste '--selftest-sources' 'Autoteste das fontes do painel'
    Secao '4h. DIAGNOSTICO DO COMPUTADOR (MODO NOTEBOOK, ETAPA A)'
    RodarAutoteste '--selftest-diagnostic' 'Autoteste do diagnostico do computador'
    Secao '4i. MODO NOTEBOOK (ETAPA B): TELA, CARGA, BATERIA, MODO E CONTA SEM A BATERIA'
    RodarAutoteste '--selftest-notebook' 'Autoteste do modo Notebook'
    Secao '4j. CALIBRACAO PELA BATERIA (ETAPA C): AMOSTRAS VALIDAS, MEDIANA, CLAMP E PERSISTENCIA'
    RodarAutoteste '--selftest-calibration' 'Autoteste da calibracao pela bateria'
    Secao '4k. IMPORTACAO DA CONTA EM PDF (13.25): DETECCAO DAS 40 DISTRIBUIDORAS, PARSERS EDP, CEMIG, LIGHT, ENEL, NEOENERGIA COELBA, NEOENERGIA PERNAMBUCO, COPEL, CPFL PAULISTA, CELESC, RGE, NEOENERGIA ELEKTRO, EQUATORIAL PARA, EQUATORIAL MARANHAO, EQUATORIAL GOIAS, CPFL PIRATININGA, ENERGISA MATO GROSSO, ENERGISA PARAIBA, ENERGISA MATO GROSSO DO SUL, EDP ESPIRITO SANTO, NEOENERGIA COSERN, NEOENERGIA BRASILIA, EQUATORIAL PIAUI, EQUATORIAL ALAGOAS, EQUATORIAL AMAPA, CPFL SANTA CRUZ, AMBAR AMAZONAS, AMBAR RORAIMA, SULGIPE, ELFSM, COCEL, ELETROCAR, HIDROPAN, MUXENERGIA, NOVA PALMA, ENERGISA SERGIPE, ENERGISA SUL-SUDESTE, ENERGISA TOCANTINS, ENERGISA RONDONIA, ENERGISA MINAS RIO E ENERGISA ACRE E LEMBRETE DE FIM DE CICLO'
    RodarAutoteste '--selftest-billimport' 'Autoteste da importacao da conta em PDF'
    Secao '4l. MONITOR ESTIMADO (13.8): SUGESTAO POR TAMANHO, FAIXA, PERGUNTA, PERSISTENCIA, VISOES, MOTOR E BATERIA'
    RodarAutoteste '--selftest-monitor' 'Autoteste do monitor estimado'

    # -------------------------------------------------------------- 5. FUNCIONAL
    Secao '5. TESTE FUNCIONAL (banco temporario)'
    $db = Join-Path $tmp 'funcional.db'
    $ult = (Get-Date).Date.AddDays(-10)
    $prox = (Get-Date).Date.AddDays(18)
    foreach ($cmd in @(
        @('--set', 'tariff', '0,7867'), @('--set', 'icms', '18'), @('--set', 'piscofins', '5,95'),
        @('--set', 'reading', $ult.ToString('yyyy-MM-dd', $ci), $prox.ToString('yyyy-MM-dd', $ci)),
        @('--set', 'psu', '650', 'bronze'), @('--set', 'bandeira', 'verde'))) { $null = ExecutarCli ($cmd + @('--db', $db)) }
    $cfg = ExecutarCli @('--config', '--db', $db)
    Check 'Configuracao: valor final do kWh 1,0201' ($cfg -match '1[.,]0201')
    Check 'Configuracao: ciclo por datas de leitura' ($cfg -match 'por datas de leitura')
    Check 'Configuracao: fonte 650 W bronze' ($cfg -match '650 W, bronze')
    Check 'Configuracao: medicao estimada (sem tomadas)' ($cfg -match 'estimada pelo PC')
    Check 'Valor invalido recusado (ICMS 150)' ((ExecutarCli @('--set', 'icms', '150', '--db', $db)) -match 'Valor inv')
    Check 'Datas de leitura invertidas recusadas' ((ExecutarCli @('--set', 'reading', '17/11/2026', '20/10/2026', '--db', $db)) -match 'Valor inv')

    $null = ExecutarCli @('--set', 'plug-add', 'Computador', 'shelly', '127.0.0.1:9', '--db', $db)
    $null = ExecutarCli @('--set', 'plug-add', 'Monitor', 'tasmota', '127.0.0.1:9', '--db', $db)
    $c2 = ExecutarCli @('--config', '--db', $db)
    Check 'Duas tomadas nomeadas cadastradas' (($c2 -match '2 tomada') -and ($c2 -match 'Computador') -and ($c2 -match 'Monitor'))
    Check 'Nome de tomada repetido e recusado' ((ExecutarCli @('--set', 'plug-add', 'monitor', 'shelly', '1.2.3.4', '--db', $db)) -match 'Valor inv')
    $null = ExecutarCli @('--set', 'plug-role', 'Monitor', 'outro', '--db', $db)
    $c3 = ExecutarCli @('--config', '--db', $db)
    Check 'Funcao da tomada: Monitor vira "Outro aparelho" pela linha de comando' (($c3 -match 'Monitor \(Tasmota, Outro aparelho\)') -and ($c3 -match 'Computador \(Shelly\)'))
    Check 'Funcao da tomada: valor invalido recusado' ((ExecutarCli @('--set', 'plug-role', 'Monitor', 'xyz', '--db', $db)) -match 'Valor inv')
    $null = ExecutarCli @('--set', 'plug-remove', 'Monitor', '--db', $db)
    Check 'Tomada removida pelo nome' ((ExecutarCli @('--config', '--db', $db)) -match '1 tomada')
    $null = ExecutarCli @('--set', 'plug', 'off', '--db', $db)
    Check 'Todas as tomadas removidas: volta a estimar' ((ExecutarCli @('--config', '--db', $db)) -match 'estimada pelo PC')

    # sondas dos sensores (CPU, placa de video, placa-mae), cada uma em processo separado: mostra o que ficou ativo neste PC
    $sonda = ExecutarCli @('--hw-probe')
    foreach ($l in ($sonda -split "`r?`n")) { if ($l.Trim()) { Info "sonda: $($l.Trim())" } }

    $c1 = ExecutarCli @('--collect', '--save', '5', '--duration', '14', '--db', $db)
    $g1 = ([regex]::Matches($c1, 'gravado:')).Count
    Check 'Coleta de 14 s gravou registros' ($g1 -ge 2) "($g1 gravados)"
    if ($g1 -lt 2) { Saida 'coleta de 14 s' $c1 }
    Check 'Coleta usou a curva da fonte' ($c1 -match '650 W, bronze')
    $st = ExecutarCli @('--dbstats', '--db', $db)
    Check 'Historico: registros so do PC estimado, sem registros invalidos' (($st -match 'invalidos=0') -and ($st -match 'SERIE\|\(PC estimado\)\|estimated') -and -not ($st -match 'measured'))
    $rel = ExecutarCli @('--report', '--raw', '--db', $db)
    $raw = LerRaw $rel
    if ($raw.Count -gt 0) {
        $dk = ParaDouble $raw['day_kwh']; $dc = ParaDouble $raw['day_cost']; $rate = ParaDouble $raw['rate']
        Check 'Relatorio: kWh de hoje > 0' ($dk -gt 0) ('{0:0.00000} kWh' -f $dk)
        Check 'Relatorio: custo = kWh x tarifa (1,0201)' ([math]::Abs($dc - $dk * $rate) -lt 1e-9) ('R$ {0:0.000000}' -f $dc)
        Check 'Relatorio: periodo do mes vai do dia seguinte a leitura ate a proxima' (($raw['period_start'] -eq $ult.AddDays(1).ToString('yyyy-MM-dd', $ci)) -and ($raw['period_end'] -eq $prox.ToString('yyyy-MM-dd', $ci)))
    } else { Check 'Relatorio com linha RAW' $false; Saida 'relatorio' $rel }
    Info ("Estatisticas do banco de teste: " + (($st -split "`r?`n" | Where-Object { $_ -match '^(TOTAL|SERIE)' }) -join ' || '))

    # -------------------------------------------------------------- 6. PAINEL
    Secao '6. PAINEL (janela aberta em modo de teste; nao mexa nela)'
    Info 'O autoteste do painel inclui a janela de boas-vindas (19 verificacoes: primeira abertura, 4 passos, pular, fechar no X, concluir, persistencia, cor dos rotulos no modo escuro, ciclo avancado no passo 4 quando a proxima leitura ja passou e aviso do monitor no passo 1, e a nota do notebook no passo 1), o tour guiado (25 verificacoes no Desktop, 17 no Notebook: primeira abertura, botao na engrenagem, passos, pular, concluir, Esc, linha de tomadas com a pergunta do monitor, passo do monitor com as 3 opcoes e persistencia, e a ausencia do passo do monitor no Notebook), a importacao da conta em PDF (24 verificacoes: botao na janela de impostos, tela de conferencia, revisao de Energisa, Ambar, Eletrocar e Piratininga, seletor de distribuidora com as 40 distribuidoras e lembrete de fim de ciclo) e o monitor estimado (12 verificacoes: janela de 3 opcoes, aviso de onde ver o consumo, sugestao de 20 W, Geral hibrido, aba Estimado e botao na engrenagem) e o botao Comprar tomada (9 verificacoes: botao na janela de tomadas, lista escondida, 3 opcoes com o nome, e cada opcao abre o link de afiliado certo) e o selo do widget (4 verificacoes: Hibrido com o PC medido e o monitor estimado, Medido sem o monitor estimado, Estimado sem tomadas, e igual ao selo do painel) e a transparência só do fundo do widget (9 verificacoes: opacidade padrão 96%, limites 0% e 100%, controle aplica 50% só no fundo com o texto opaco, troca de tema reaplica, gravação e volta para 96%, controle em 0% com o fundo transparente e cartão sem borda) e o gráfico em tempo real e a rosca "Para onde vão os watts" (9 verificacoes: 7 faixas com buffer curto e banco longo, downsample, médias e fatias somando 100, "(estimativa)", modo e botões de faixa, linha do buffer, fatias do banco com W e %, troca de faixa mudando a janela e rosca vazia sem componentes) e o seletor de tipo de gráfico (9 verificacoes: geometria das barras, padrão linha, valor desconhecido e donut antigo, ida e volta no banco, banco novo, botões só no modo live, barras e linha) e o seletor Barra/Linha da janela do dia e a cor da linha do tempo real (13 verificacoes: padrao barra, valor desconhecido, ida e volta no banco, banco novo, barras, linha com a dica e o callback, voltar para barra e construtor com linha, e cor da linha: padrao AccentText, ida e volta no banco, banco novo, Polyline sempre AccentText e barras sempre AccentText) e o primeiro lote da 13.22 (22 verificacoes: tema Automático: padrão null, valor desconhecido, ida e volta no banco, banco novo e os 3 botões; explicação do cálculo: diálogo com tarifa, bandeira, ICMS, PIS/COFINS e tarifa efetiva, conta do ciclo, sem medições e modo valor final, valor clicável; exportar CSV: cabeçalho com 15 colunas, janelas dos períodos, sem registros, gravação em arquivo e botão na barra do gráfico; comparação com a conta: guarda kWh e ciclo, ida e volta no banco, banco novo, cartão some sem conta, sem medições no ciclo e cobertura de 50%) e a acessibilidade da 13.23 (16 verificacoes: alto contraste: dicionário com 25 chaves, texto branco e destaque dourado, NormalizedTheme aceita contrast, ApplyTheme troca as cores e marca o botão, barra de título e ícone acompanham, ida e volta no banco e voltar para Automático; tamanho da fonte: padrão 100%, valor desconhecido volta para o passo mais próximo, grava 115 e lê de volta, banco novo lê 100, aplicar 130 reescreve os recursos e o seletor mostra o passo salvo; sugestão: só sugere com Windows em alto contraste e sem tema escolhido, aviso escondido na boas-vindas e aceitar grava contrast) e a rosca "Para onde vão os watts" no desktop medido da 13.24 (9 verificacoes: reescala somando o medido, LossW como resíduo, fontes estimado preservadas, breakdown na amostra gravada e no snapshot, fatias "(estimativa)" com 100%, estimador sem breakdown, amostras sem componentes, duas tomadas no PC e estimador na bateria) e a restauracao do historico da Tapo da 13.25 (5 verificacoes: botao Restaurar historico so na Tapo, pergunta unica com total, periodo e botoes, escolha preservada ao editar, dia antigo sem detalhe por hora e cartao Para onde vao os watts carregando fora do tempo real) e o atualizador automático (20 verificacoes: versão mais nova, igual e mais antiga que a atual, tags v13.27.0 e 13.27, tag inválida, JSON da release com e sem o Setup.exe, asset com nome errado e link fora do GitHub ignorados, release sem o .sha256, falha sem internet, download com HTTP de mentira e SHA256 certo, SHA256 divergente recusado e apagado, download fora do GitHub recusado, e agendamento: abertura sempre verifica, com o app rodando só 4 h depois da última ou sem nunca ter verificado) e a seguranca 13.26 no painel (3 verificacoes: janela da tomada recusa Tapo com IP publico, permissao do protocolo antigo preservada ao editar e nome com = + - @ nao vira formula no CSV). O autoteste de CLI inclui a seguranca da Tapo com 6 verificacoes novas da 13.26 (IP privado aceito e normalizado, IP publico/nome/.local recusados, loopback/CGNAT/link-local/porta recusados, cadastro antigo le protocolo antigo desligado e ligado persiste, sem permissao a senha nao e enviada ao protocolo antigo e com permissao ele le), a recuperacao do historico da Tapo com 10 verificacoes da 13.25 (detectar sem gravar, importar 3 meses sem espalhar o dia pelas horas, nao duplicar, virada de trimestre e ano, trimestre recusado ou malformado parcial, dia parcial, estimativa do PC, consentimento e persistencia da escolha), a importacao da conta (328 verificacoes: deteccao das 40 distribuidoras, parsers EDP, Cemig, Light, Enel, Neoenergia Coelba, Neoenergia Pernambuco, Copel, CPFL Paulista, Celesc, RGE, Neoenergia Elektro, Equatorial Pará, Equatorial Maranhão, Equatorial Goiás, CPFL Piratininga, Energisa Mato Grosso, Energisa Paraíba, Energisa Mato Grosso do Sul, EDP Espírito Santo, Neoenergia Cosern, Neoenergia Brasília, Equatorial Piauí, Equatorial Alagoas, Equatorial Amapá, CPFL Santa Cruz, Âmbar Amazonas, Âmbar Roraima, Sulgipe, ELFSM, Cocel, Eletrocar, Hidropan, Muxenergia, Nova Palma Energia, Energisa Sergipe, Energisa Sul-Sudeste, Energisa Tocantins, Energisa Rondônia, Energisa Minas Rio e Energisa Acre, leitor de PDF com tetos de tamanho/paginas/palavras/texto e lembrete, incluindo o aviso que volta a cada fim de ciclo), os ciclos da conta (8 verificacoes: datas de leitura em dia quando a proxima leitura ja passou) e o monitor estimado (24 verificacoes: sugestao por tamanho, faixa, pergunta, persistencia, visoes, motor com o PC medido e estimado, sem monitor e na bateria). Esperado: 1067 verificacoes no total no Desktop e 1058 no Notebook (1066 sem a tarefa de inicio com o Windows e sem banco real no Desktop, 1057 no Notebook; +1 com a tarefa, +1 com banco real — 1066 a 1068 no Desktop, 1057 a 1059 no Notebook).'
    $arq = Join-Path $tmp 'painel.txt'
    $dbPainel = Join-Path $tmp 'painel.db'
    $argumentos = '--smoke "{0}" --db "{1}" --save 5' -f $arq, $dbPainel
    if (-not $SemWinD) { $argumentos += ' --wind'; Info 'Vai simular o atalho Win+D duas vezes: a tela pode piscar.' }
    $t6 = Get-Date
    $proc = Start-Process -FilePath $exe -ArgumentList $argumentos -PassThru
    $null = $proc.Handle
    $saiu = $proc.WaitForExit(360000)
    if (-not $saiu) { try { $proc.Kill() } catch { }; Check 'Painel encerrou sozinho' $false '(passou de 360 s; foi fechado a forca)' }
    else { Check 'Painel encerrou sozinho' $true ("(codigo de saida {0}, {1:0} s)" -f $proc.ExitCode, ((Get-Date) - $t6).TotalSeconds) }
    if (Test-Path $arq) {
        $linhasPainel = @(Get-Content $arq -Encoding UTF8 | Where-Object { $_.Trim().Length -gt 0 })
        $contados = 0
        foreach ($l in $linhasPainel) {
            if ($l.StartsWith('OK ')) { Check $l.Substring(3) $true; $contados++ }
            elseif ($l.StartsWith('FAIL ')) { Check $l.Substring(5) $false; $contados++ }
            elseif ($l.StartsWith('INFO ')) { Info $l.Substring(5) }
        }
        $linhaFim = $linhasPainel | Where-Object { $_ -like 'FIM *' } | Select-Object -First 1
        Check 'O painel terminou todas as verificacoes' ([bool]($linhaFim -and ($linhaFim -eq ('FIM ' + $contados)))) ("(" + $contados + " verificacoes, linha final: " + $linhaFim + ")")
    } else { Check 'O painel gravou o arquivo de resultado' $false }
    $sc = Join-Path $tmp 'painel.db'
    if (Test-Path $sc) {
        $stP = ExecutarCli @('--dbstats', '--db', $sc)
        Info ("Estatisticas do banco do painel: " + (($stP -split "`r?`n" | Where-Object { $_ -match '^(TOTAL|SERIE)' }) -join ' || '))
        Check 'Banco do painel sem registros invalidos' ($stP -match 'invalidos=0')
        # A tomada "Computador" e renomeada para "PC do escritorio" no meio do autoteste do painel, e cada
        # amostra guarda o nome da tomada na hora da gravacao: a serie pode ter um nome ou o outro, conforme
        # a fase do temporizador de gravacao na hora da renomeacao. Aceitar os dois nao afrouxa o teste: ele
        # continua exigindo uma serie medida por tomada (mais o PC estimado), so nao prende o nome antigo.
        Check 'Banco do painel tem linhas separadas por tomada (Computador e Monitor) e do PC estimado' ((($stP -match 'SERIE\|Computador\|measured') -or ($stP -match 'SERIE\|PC do escritorio\|measured')) -and ($stP -match 'SERIE\|Monitor\|measured') -and ($stP -match 'SERIE\|\(PC estimado\)\|estimated'))
    }

    # -------------------------------------------------------------- 7. DADOS REAIS
    Secao '7. SEUS DADOS REAIS (copia, somente leitura)'
    if (Test-Path $bd) {
        $copia = Join-Path $tmp 'real.db'
        Copy-Item $bd $copia -Force
        foreach ($ext in @('-wal', '-shm')) { if (Test-Path ($bd + $ext)) { Copy-Item ($bd + $ext) ($copia + $ext) -Force } }
        $stR = ExecutarCli @('--dbstats', '--db', $copia)
        foreach ($l in ($stR -split "`r?`n" | Where-Object { $_ -match '^(TOTAL|SERIE)' })) { Info $l }
        Check 'Historico real sem registros invalidos' ($stR -match 'invalidos=0')
        $cfgR = ExecutarCli @('--config', '--db', $copia)
        foreach ($l in ($cfgR -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 })) { Info ("config: " + $l.Trim()) }
        $relR = LerRaw (ExecutarCli @('--report', '--raw', '--db', $copia))
        if ($relR.Count -gt 0) { Info ("Periodo atual: {0} a {1}; hoje {2} kWh; mes {3} kWh; valor do kWh {4}" -f $relR['period_start'], $relR['period_end'], $relR['day_kwh'], $relR['month_kwh'], $relR['rate']) }
    } else { Info 'Voce ainda nao tem banco real (o painel nunca rodou nesta conta).' }
}

# ------------------------------------------------------------------ RESUMO E RELATORIO
$falhas = @($resultados | Where-Object { -not $_.Ok })
$fim = Get-Date
$cab = New-Object System.Collections.Generic.List[string]
$cab.Add('RELATORIO DE TESTE DO POWERMONITOR')
$cab.Add(('Gerado em {0} ({1:0} s de teste)' -f $fim.ToString('dd/MM/yyyy HH:mm:ss'), ($fim - $inicio).TotalSeconds))
$cab.Add(('RESUMO: {0} verificacoes, {1} OK, {2} FALHA(S)' -f $resultados.Count, ($resultados.Count - $falhas.Count), $falhas.Count))
if ($falhas.Count -gt 0) {
    $cab.Add('')
    $cab.Add('FALHAS:')
    foreach ($f in $falhas) { $cab.Add(('  [{0}] {1} {2}' -f $f.Secao, $f.Nome, $f.Detalhe)) }
}
$todas = New-Object System.Collections.Generic.List[string]
$todas.AddRange($cab)
$todas.AddRange($corpo)
[IO.File]::WriteAllLines($relatorio, $todas, (New-Object Text.UTF8Encoding $true))
try {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction Stop }
} catch {
    Info ("Nao foi possivel remover a pasta temporaria '$tmp': $($_.Exception.Message)")
}

Write-Host ''
if ($falhas.Count -eq 0) { Write-Host ('RESULTADO: TUDO OK ({0} verificacoes)' -f $resultados.Count) -ForegroundColor Green }
else { Write-Host ('RESULTADO: {0} FALHA(S) em {1} verificacoes' -f $falhas.Count, $resultados.Count) -ForegroundColor Red }
Write-Host ''
Write-Host 'Relatorio salvo em:' -ForegroundColor Cyan
Write-Host ("  " + $relatorio)
Write-Host 'Envie esse arquivo para analise.' -ForegroundColor Cyan

if ($reabrir -and (Test-Path $reabrir)) {
    Write-Host 'Reabrindo o PowerMonitor...'
    Start-Process -FilePath $reabrir -ArgumentList '--background' | Out-Null
}
if ($falhas.Count -eq 0) { exit 0 } else { exit 1 }
