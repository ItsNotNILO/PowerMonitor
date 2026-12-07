# Procura codigo que nao e usado (usings, membros privados, atribuicoes e parametros). So LE: nao altera nenhum arquivo do projeto.
# Compila a solucao do zero em Debug com os analisadores ligados (Directory.Build.props + analise\codigo.globalconfig) e junta o que
# eles apontam em analise-resultado.txt. Mande esse arquivo para eu decidir o que remover.
# Rode:  analisar-codigo.cmd   (nao precisa de administrador; leva alguns minutos)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Set-Location $PSScriptRoot

$saida = Join-Path $PSScriptRoot 'analise-resultado.txt'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Write-Host 'Nao encontrei o dotnet.' -ForegroundColor Red; exit 1 }

Write-Host 'Compilando do zero, com a analise ligada (Debug) ... pode levar alguns minutos.'
$texto = & dotnet build 'PowerMonitor.sln' -c Debug --no-incremental -p:AnalisarCodigo=true -v:minimal 2>&1 | Out-String
$codigo = $LASTEXITCODE
if ($codigo -ne 0) {
    $texto | Set-Content -Path $saida -Encoding UTF8
    Write-Host 'A compilacao falhou. O texto completo esta em analise-resultado.txt: mande esse arquivo.' -ForegroundColor Red
    exit 1
}

$nomes = @{
    'IDE0005' = 'using desnecessario'
    'IDE0051' = 'membro privado nunca usado'
    'IDE0052' = 'membro privado gravado e nunca lido'
    'IDE0059' = 'atribuicao desnecessaria'
    'IDE0060' = 'parametro nao usado'
    'IDE0079' = 'supressao desnecessaria'
}
$raiz = $PSScriptRoot + '\'
$achados = @()
foreach ($linha in ($texto -split "`r?`n")) {
    if ($linha -match '^(?<arq>.+?)\((?<lin>\d+),\d+\): warning (?<regra>IDE\d+|CA\d+|CS\d+): (?<msg>.*?)(\s+\[.*\])?$') {
        if ($Matches.regra -eq 'CS1591') { continue }
        $arq = $Matches.arq.Replace($raiz, '')
        $achados += [pscustomobject]@{ Regra = $Matches.regra; Arquivo = $arq; Linha = [int]$Matches.lin; Msg = $Matches.msg.Trim() }
    }
}
$achados = $achados | Sort-Object Regra, Arquivo, Linha, Msg -Unique

$out = @()
$out += 'ANALISE DE CODIGO SEM USO - PowerMonitor'
$out += ('Gerado em ' + (Get-Date).ToString('dd/MM/yyyy HH:mm:ss'))
$out += ''
$out += 'RESUMO (quantidade por tipo)'
if (@($achados).Count -eq 0) { $out += '  Nada apontado.' }
foreach ($g in ($achados | Group-Object Regra | Sort-Object Name)) {
    $rotulo = $nomes[$g.Name]
    if (-not $rotulo) { $rotulo = 'outro aviso' }
    $out += ('  {0,4}  {1}  ({2})' -f $g.Count, $g.Name, $rotulo)
}
$out += ''
$out += 'DETALHE (arquivo(linha): regra: mensagem)'
foreach ($a in $achados) { $out += ('  {0}({1}): {2}: {3}' -f $a.Arquivo, $a.Linha, $a.Regra, $a.Msg) }
$out | Set-Content -Path $saida -Encoding UTF8

Write-Host ''
Write-Host ('Pronto: {0} apontamento(s). Resultado em {1}' -f @($achados).Count, $saida) -ForegroundColor Green
foreach ($g in ($achados | Group-Object Regra | Sort-Object Name)) { Write-Host ('  {0,4}  {1}' -f $g.Count, $g.Name) }
Write-Host 'Mande o analise-resultado.txt para eu decidir o que remover.'
