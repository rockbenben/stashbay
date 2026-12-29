#Requires -Version 7.0
# 为截图和布局探针准备同一套真实数据。调用方创建专用工作区并设置 STASHBAY_HOME。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$Executable
)

$ErrorActionPreference = 'Stop'
# 只在新工作区写入固定文件名，以免覆盖已有文件或更改已有 Git 仓库。
New-Item -ItemType Directory -Path $Workspace | Out-Null

function New-FixtureFile {
    param([string]$Path, [int]$Size)

    $directory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }

    # 伪随机填充：全零会被某些列当成"空文件"，大小与内容都要像个真东西
    $buffer = New-Object byte[] $Size
    for ($i = 0; $i -lt $Size; $i++) { $buffer[$i] = [byte](0x21 + ($i % 0x5e)) }

    $head = [System.Text.Encoding]::UTF8.GetBytes('StashBay fixture')
    if ($Size -ge $head.Length) { [Array]::Copy($head, $buffer, $head.Length) }

    [System.IO.File]::WriteAllBytes($Path, $buffer)
}

# 这些名字与尺寸是 SeedRunner 写死的清单，改名等于换数据
New-FixtureFile -Path (Join-Path $workspace 'inbox\a.txt') -Size 200
New-FixtureFile -Path (Join-Path $workspace 'inbox\改过的.txt') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\被删掉的.txt') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\大文件.bin') -Size 300000
New-FixtureFile -Path (Join-Path $workspace 'inbox\素材\字幕.srt') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\素材\纹理.png') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\素材\音效.wav') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\设计稿-首页-2026年第三季度-最终版-张三李四王五复核.psd') -Size 100
New-FixtureFile -Path (Join-Path $workspace 'inbox\季度报表 (修订).xlsx') -Size 100
New-Item -ItemType Directory -Force -Path (Join-Path $workspace 'inbox\空目录') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $workspace 'out') | Out-Null

New-FixtureFile -Path (Join-Path $workspace 'repo\src\components\VeryLongComponentNameThatIsSureToBeTruncatedInTheNameColumn.tsx') -Size 400
New-FixtureFile -Path (Join-Path $workspace 'repo\src\utils\path-mapper.ts') -Size 200
New-FixtureFile -Path (Join-Path $workspace 'repo\README.md') -Size 200

# 仓库那一列要显示"来源分支"，得是个真 git 仓库；没有 git 就只少那一列
if (Get-Command git -ErrorAction SilentlyContinue)
{
    Push-Location (Join-Path $workspace 'repo')
    try
    {
        & git init -q | Out-Null
        if ($LASTEXITCODE) { throw 'Fixture git init failed' }
        & git config core.longpaths true
        if ($LASTEXITCODE) { throw 'Fixture Git long-path configuration failed' }
        & git add -A | Out-Null
        if ($LASTEXITCODE) { throw 'Fixture git add failed' }
        & git -c user.email=fixture@localhost -c user.name=fixture commit -q -m 'fixture' | Out-Null
        if ($LASTEXITCODE) { throw 'Fixture git commit failed' }
        & git checkout -q -b feature/stash-demo | Out-Null
        if ($LASTEXITCODE) { throw 'Fixture git checkout failed' }
    }
    finally
    {
        Pop-Location
    }
    Write-Host '  仓库夹具：git 已初始化，分支 feature/stash-demo'
}
else
{
    Write-Host '  仓库夹具：本机没有 git，"来源分支"那一列会是空的'
}

$marker = Join-Path ([IO.Path]::GetTempPath()) 'filestash-smoke.txt'
if (Test-Path -LiteralPath $marker) { Remove-Item -LiteralPath $marker }
$process = Start-Process -FilePath $Executable -ArgumentList @('--seed', ('"' + $Workspace + '"')) -WindowStyle Hidden -Wait -PassThru
if (-not (Test-Path -LiteralPath $marker)) { throw '--seed 没写结果文件' }
$report = (Get-Content -LiteralPath $marker -Raw).Trim()
if ($process.ExitCode -ne 0 -or $report -notmatch '^OK groups=') { throw "--seed 失败：$report （退出码 $($process.ExitCode)）" }
Write-Host "  $report"
