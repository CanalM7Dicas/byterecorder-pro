param(
    [string]$Tag = "v0.3.0",
    [string]$Repo = "CanalM7Dicas/byterecorder-pro",
    [string]$Exe = "$PSScriptRoot\..\dist\ByteRecorder.exe"
)
# Publica o ByteRecorder.exe como Release no GitHub usando a credencial já guardada pelo Git.
$ErrorActionPreference = "Stop"
$Exe = (Resolve-Path $Exe).Path
$cred = "protocol=https`nhost=github.com`n`n" | git credential fill
$tok = ($cred | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
if (-not $tok) { throw "Não consegui a credencial do GitHub. Faça um 'git push' uma vez para autenticar." }
$h = @{ Authorization = "Bearer $tok"; Accept = "application/vnd.github+json"; "User-Agent" = "byterecorder-release" }

$sha = (git -C "$PSScriptRoot\.." rev-parse HEAD).Trim()
$body = @{
    tag_name = $Tag; target_commitish = $sha; name = "ByteRecorder $Tag"
    body = "Gravador de tela portátil para Windows 10/11. Baixe o ByteRecorder.exe e execute, sem instalar.`n`n- Captura de tela inteira e de janela`n- Modo jogo automático`n- Enquadramento para telas esticadas`n- Zoom, sombra do mouse e marcador`n- Aviso na tela (fora do vídeo) quando zoom ou marcador está ligado`n- Atalhos F9 / F10 / F11"
    draft = $false; prerelease = $false
} | ConvertTo-Json
$bytes = [Text.Encoding]::UTF8.GetBytes($body)   # o PowerShell 5.1 enviaria os acentos em outra codificação
try { $rel = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$Repo/releases" -Headers $h -Body $bytes -ContentType "application/json; charset=utf-8" }
catch { $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/tags/$Tag" -Headers $h }   # já existe
"Release: $($rel.html_url)"

foreach ($a in $rel.assets) { if ($a.name -eq "ByteRecorder.exe") { Invoke-RestMethod -Method Delete -Uri $a.url -Headers $h } }
$up = "https://uploads.github.com/repos/$Repo/releases/$($rel.id)/assets?name=ByteRecorder.exe"
"Enviando $([math]::Round((Get-Item $Exe).Length/1MB)) MB..."
$h2 = $h.Clone(); $h2["Content-Type"] = "application/octet-stream"
$null = Invoke-RestMethod -Method Post -Uri $up -Headers $h2 -InFile $Exe -TimeoutSec 1800
"PRONTO: $($rel.html_url)"
