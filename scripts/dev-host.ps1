<#
  개발용 호스트: Folderss 없이 AutoClick 플러그인만 창으로 띄운다(tools/DevHost).
  - 플러그인을 빌드해 zip을 만들고, Folderss와 같은 방식(PluginLoadContext)으로 불러 창으로 띄운다.
  - 화면은 Folderss 저장소의 테마·Controls.xaml(없으면 내장 테마·Controls.xaml)을 읽어 본체와 같은 모양.
  - 테마를 주지 않으면 Folderss가 지금 쓰는 테마(%LOCALAPPDATA%\Folderss\theme.txt).
  - 플러그인 설정은 Folderss와 같은 %LOCALAPPDATA%\Folderss\plugin-data\<플러그인 id>를 쓴다(-PluginData로 바꿈).
    DevHost와 Folderss에서 동시에 열면 settings.json을 서로 덮어쓰므로 한쪽만 연다.
  - -Data 폴더(기본 %LOCALAPPDATA%\autoclick-devhost)에는 DevHost 자신의 것만: 실행마다 푼 플러그인(extracted)·devhost-error.log.

  사용: pwsh scripts/dev-host.ps1 [-Theme <Black|Light|Nord|…>] [-Folderss <Folderss 저장소>] [-NoBuild] [-Data <폴더>] [-PluginData <폴더>]
#>
param(
    [string]$Theme = '',
    [string]$Folderss = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'Folderss'),
    [switch]$NoBuild,
    [string]$Data = (Join-Path $env:LOCALAPPDATA 'autoclick-devhost'),
    [string]$PluginData = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$zip = Join-Path $repo 'src\AutoClick\bin\Release\net8.0-windows\AutoClick.zip'

if (-not $PluginData) {
    $id = (Get-Content (Join-Path $repo 'src\AutoClick\plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json).id
    $PluginData = Join-Path $env:LOCALAPPDATA "Folderss\plugin-data\$id"
}

if (Get-Process -Name 'Folderss' -ErrorAction SilentlyContinue) {
    Write-Warning "Folderss가 실행 중입니다. DevHost는 Folderss와 같은 플러그인 데이터 폴더를 쓰므로, Folderss에서 AutoClick을 열어 두었다면 닫으세요(설정을 서로 덮어씀)."
}

if (-not $NoBuild) {
    dotnet build (Join-Path $repo 'src\AutoClick') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw '플러그인 빌드 실패' }
}
if (-not (Test-Path $zip)) { throw "플러그인 zip이 없습니다: $zip (-NoBuild 없이 다시 실행)" }

$project = Join-Path $repo 'tools\DevHost'
$exe = Join-Path $project 'bin\Debug\net8.0-windows\DevHost.exe'
Get-Process -Name 'DevHost' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
dotnet build $project -c Debug --nologo -v q | Out-Host
if ($LASTEXITCODE -ne 0) { throw '개발용 호스트 빌드 실패' }

$arguments = @('--zip', "`"$zip`"", '--data', "`"$Data`"", '--plugin-data', "`"$PluginData`"")
if (Test-Path (Join-Path $Folderss 'Folderss\Themes\Controls.xaml')) {
    $arguments += @('--folderss', "`"$Folderss`"")
}
if ($Theme) { $arguments += @('--theme', $Theme) }
$process = Start-Process $exe -ArgumentList $arguments -PassThru
"플러그인 단독 실행: PID $($process.Id) — 플러그인 데이터: $PluginData"
