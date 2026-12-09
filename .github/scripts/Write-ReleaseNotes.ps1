param (
    [Parameter(Mandatory)]
    [string] $Tag,

    [Parameter(Mandatory)]
    [ValidatePattern('\A[A-Za-z0-9-]+/[A-Za-z0-9._-]+\z')]
    [string] $Repository,

    [string] $ArchivePath = 'Netch.7z',
    [string] $OutputPath = 'release-notes.md',
    [string] $NotesDirectory
)

$ErrorActionPreference = 'Stop'
if (-not $NotesDirectory) {
    $NotesDirectory = Join-Path $PSScriptRoot '../../docs/release-notes'
}

$archive = Get-Item -LiteralPath $ArchivePath
if ($archive.PSIsContainer -or $archive.Name -cne 'Netch.7z') {
    throw 'Expected the release archive Netch.7z.'
}
$hash = (Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash.ToLowerInvariant()

$notes = ''
if ($Tag -match '\A(?:Netch[._-]?)?v?(?<version>[0-9]+(?:\.[0-9]+){2,3}(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?)\z') {
    $notesPath = Join-Path $NotesDirectory ($Matches.version + '.md')
    if (Test-Path -LiteralPath $notesPath -PathType Leaf) {
        $notes = [IO.File]::ReadAllText((Get-Item -LiteralPath $notesPath).FullName).Trim() -replace '\r\n?', "`n"
    }
}
if (-not $notes) {
    $notes = "本版本未附独立更新说明。功能和使用说明见 [项目 README](https://github.com/$Repository#readme)。"
}

# Older clients read the third matching table row as the asset and checksum.
# Keep it before any release-note tables, but leave the label out of their changelog.
$body = @(
    '[![](https://img.shields.io/badge/Telegram-Channel-blue)](https://t.me/netch_channel) [![](https://img.shields.io/badge/Telegram-Group-green)](https://t.me/netch_group)'
    ''
    '**校验和（SHA-256）**'
    ''
    '| 文件名 | SHA256 |'
    '| :- | :- |'
    "| Netch.7z | $hash |"
    ''
    '## 更新日志'
    ''
    $notes
    ''
    '## 下载与启动'
    ''
    '下载 `Netch.7z` 并完整解压，保留 `Netch` 文件夹内的目录结构，再运行 `Netch.exe`。使用驱动或修改路由的模式需要相应系统权限。'
)
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[IO.File]::WriteAllText($output, ($body -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
