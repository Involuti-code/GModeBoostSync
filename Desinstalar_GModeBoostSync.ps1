# Encerra GModeBoostSync, remove da inicializacao e restaura PERFBOOSTMODE=2 (Agressivo)
Stop-Process -Name "GModeBoostSync" -Force -ErrorAction SilentlyContinue
Remove-ItemProperty -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "GModeBoostSync" -ErrorAction SilentlyContinue
powercfg /setacvalueindex SCHEME_CURRENT 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 2
powercfg /setdcvalueindex SCHEME_CURRENT 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 2
powercfg /setactive SCHEME_CURRENT
Write-Host "GModeBoostSync encerrado, removido da inicializacao e Turbo Boost restaurado para Agressivo (2)."
