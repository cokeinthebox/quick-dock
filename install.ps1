# QuickDock 설치 / 업데이트 / 제거
#   설치:  irm https://raw.githubusercontent.com/cokeinthebox/quick-dock/main/install.ps1 | iex
#   제거:  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/cokeinthebox/quick-dock/main/install.ps1))) -Uninstall
param(
    [switch]$Uninstall,
    [switch]$NoStartup,
    [string]$ImportConfig = ''
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$repo    = 'cokeinthebox/quick-dock'
$dir     = Join-Path $env:LOCALAPPDATA 'Programs\QuickDock'
$exe     = Join-Path $dir 'QuickDock.exe'
$menuLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'QuickDock.lnk'
$bootLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'QuickDock.lnk'

Get-Process QuickDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if ($Uninstall) {
    Remove-Item $menuLnk, $bootLnk -Force -ErrorAction SilentlyContinue
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'QuickDock을 제거했어요. (바탕화면 아이콘을 숨겼다면: 바탕화면 우클릭 > 보기 > 바탕 화면 아이콘 표시)'
    return
}

New-Item -ItemType Directory -Force $dir | Out-Null

Write-Host '최신 버전 확인 중...'
$rel   = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'QuickDock-Installer' }
$asset = $rel.assets | Where-Object { $_.name -eq 'QuickDock.exe' } | Select-Object -First 1
if (-not $asset) { throw '릴리스에서 QuickDock.exe를 찾지 못했어요.' }
Write-Host "$($rel.tag_name) 내려받는 중..."
$tmp = "$exe.new"
Invoke-WebRequest $asset.browser_download_url -OutFile $tmp -UseBasicParsing
# 끝나는 중인 이전 프로세스가 파일을 잡고 있어도 교체되도록: 기존 exe는 이름만 바꿔 치워둠 (실행 중인 exe도 이름 변경은 가능)
Get-ChildItem $dir -Filter 'QuickDock.old*.exe' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
if (Test-Path $exe) { Move-Item $exe (Join-Path $dir ("QuickDock.old{0}.exe" -f [DateTime]::Now.Ticks)) -Force }
Move-Item $tmp $exe -Force

if ($ImportConfig -and (Test-Path $ImportConfig) -and -not (Test-Path (Join-Path $dir 'QuickDock.json'))) {
    Copy-Item $ImportConfig (Join-Path $dir 'QuickDock.json')
    Write-Host '기존 설정을 가져왔어요.'
}

$ws = New-Object -ComObject WScript.Shell
$l = $ws.CreateShortcut($menuLnk); $l.TargetPath = $exe; $l.WorkingDirectory = $dir; $l.Description = 'QuickDock 런처'; $l.Save()
if (-not $NoStartup) {
    $l = $ws.CreateShortcut($bootLnk); $l.TargetPath = $exe; $l.Arguments = '--tray'; $l.WorkingDirectory = $dir; $l.Save()
}

Start-Process $exe
Write-Host ''
Write-Host "QuickDock $($rel.tag_name) 설치 완료 → $dir"
Write-Host ' - Ctrl + Alt + D 로 열고 닫기 (트레이 아이콘 클릭도 가능)'
Write-Host ' - 시작 메뉴에서 QuickDock 검색해도 열려요'
if (-not $NoStartup) { Write-Host ' - 윈도우 켤 때 트레이에서 자동 실행돼요' }
Write-Host ' - 새 버전이 올라오면 자동으로 업데이트돼요'
