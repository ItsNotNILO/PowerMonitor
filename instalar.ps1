# Instala o PowerMonitor em C:\PowerMonitor (lugar fixo), cria atalhos na Area de Trabalho e no Menu Iniciar
# e abre o programa. Rode no terminal como administrador:  .\instalar.cmd
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Set-Location $PSScriptRoot

$destino = 'C:\PowerMonitor'
$exe = Join-Path $destino 'PowerMonitor.exe'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Abra o terminal como administrador e rode de novo.' -ForegroundColor Red
    exit 1
}

$rodando = Get-Process -Name 'PowerMonitor' -ErrorAction SilentlyContinue
if ($rodando) {
    Write-Host 'O PowerMonitor esta aberto. Clique com o botao direito no icone da bandeja, escolha Sair, e rode de novo.' -ForegroundColor Yellow
    exit 1
}

Write-Host "Publicando em $destino ..."
# Autocontido (13.17 Corrigido3): o publicar dependente de framework (--self-contained false) pedia para
# instalar o .NET 10 ao abrir o C:\PowerMonitor\PowerMonitor.exe, mesmo com o Desktop Runtime 10 instalado
# (o exe da pasta de compilacao rodava normal). O Setup.exe ja era autocontido e nunca pedia nada, entao
# a instalacao por aqui passa a ser igual a dele: o .NET vai junto, sem depender do runtime da maquina.
& dotnet publish 'src\PowerMonitor.Desktop' -c Release -r win-x64 --self-contained true -o $destino
if ($LASTEXITCODE -ne 0) {
    Write-Host 'Falhou ao publicar. Copie o texto acima e envie.' -ForegroundColor Red
    exit 1
}

if (-not (Test-Path $exe)) {
    Write-Host "Nao encontrei $exe depois de publicar." -ForegroundColor Red
    exit 1
}
$dados = @(Get-ChildItem (Join-Path $destino 'data') -Filter 'cpus_*.json' -ErrorAction SilentlyContinue).Count
if ($dados -eq 0) {
    Write-Host 'AVISO: a tabela de CPUs (pasta data) nao foi copiada; o TDP da CPU nao sera encontrado.' -ForegroundColor Yellow
}

$ws = New-Object -ComObject WScript.Shell
$pastas = @([Environment]::GetFolderPath('Desktop'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'))
foreach ($pasta in $pastas) {
    $atalho = $ws.CreateShortcut((Join-Path $pasta 'PowerMonitor.lnk'))
    $atalho.TargetPath = $exe
    $atalho.WorkingDirectory = $destino
    $atalho.Description = 'Consumo de energia do PC'
    $atalho.Save()
}

Write-Host ''
Write-Host 'Instalado.' -ForegroundColor Green
Write-Host "  Programa:  $exe"
Write-Host '  Atalhos:   Area de Trabalho e Menu Iniciar (procure por PowerMonitor)'
Write-Host ''
Write-Host 'Proximo passo: com o programa aberto, clique com o botao direito no icone da bandeja'
Write-Host '(pode estar em "Mostrar icones ocultos", a setinha ^) e marque "Iniciar com o Windows".'
Write-Host 'Depois confira no Agendador de Tarefas > Biblioteca do Agendador de Tarefas (F5 para atualizar): tarefa "PowerMonitor".'
Write-Host ''
Start-Process -FilePath $exe -WorkingDirectory $destino
