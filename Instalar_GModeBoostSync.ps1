# Compila GModeBoostSync.cs nativamente com o .NET Framework do Windows,
# registra no logon do usuario atual (sem precisar de Admin) e inicia em segundo plano.

$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$src = Join-Path $dir "GModeBoostSync.cs"
$exe = Join-Path $dir "GModeBoostSync.exe"

if (-not (Test-Path $csc)) {
    throw "Compilador C# nativo nao encontrado em: $csc"
}

Write-Host "1/3 Encerrando instancia anterior (se existir)..."
Stop-Process -Name "GModeBoostSync" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

Write-Host "2/3 Compilando GModeBoostSync.exe..."
& $csc /nologo /target:winexe /optimize+ /out:$exe $src
if ($LASTEXITCODE -ne 0) {
    throw "Falha na compilacao (codigo $LASTEXITCODE)."
}

Write-Host "3/3 Registrando no logon (HKCU\...\Run) e iniciando em segundo plano..."
Set-ItemProperty -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "GModeBoostSync" -Value "`"$exe`""
Start-Process "explorer.exe" -ArgumentList "`"$exe`""
Start-Sleep -Seconds 2

$proc = Get-Process -Name "GModeBoostSync" -ErrorAction SilentlyContinue
if ($proc) {
    Write-Host ("OK! GModeBoostSync ativo (PID={0}, RAM={1} MB)." -f $proc.Id, [math]::Round($proc.WorkingSet64/1MB, 1))
    Write-Host ("Log em tempo real: {0}" -f (Join-Path $dir "gmode_sync.log"))
} else {
    Write-Warning "Executavel compilado, mas o processo nao foi detectado. Verifique o arquivo gmode_sync.log."
}
