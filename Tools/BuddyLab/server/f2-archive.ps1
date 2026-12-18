# Start each new lesson with the full frame budget. CheckOnly and ImportOnly
# never rotate. An interrupted import keeps its source in SavedVariables.
function Start-F2LessonArchive([string]$Root,[IO.FileInfo]$File,[string]$Hash,[string]$Dotnet,[string]$Runner) {
    $Root = [IO.Path]::GetFullPath($Root)
    $tree = [IO.Path]::GetFullPath((Join-Path $Root 'clients/wow335a/WTF/Account'))
    if ($Hash -cnotmatch '^[A-F0-9]{64}$' -or $File.Name -cne 'F2Observer.lua' -or
        $File.Directory.Name -ne 'SavedVariables' -or $File.Directory.Parent.Parent.FullName -ne $tree) {
        throw 'Неверный путь урока F2.'
    }
    $archive = Join-Path $Root 'datasets/f2'
    $report = Join-Path $archive "lesson-$Hash.json"
    foreach ($path in $File.FullName,$archive) {
        $item = Get-Item -LiteralPath $path -Force
        while ($item.FullName -ne $Root) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ссылка в пути урока F2.' }
            $item = if ($item -is [IO.DirectoryInfo]) { $item.Parent } else { $item.Directory }
            if (!$item) { throw 'Путь вне лаборатории.' }
        }
    }
    $json = & $Dotnet $Runner --manual-session $File.FullName
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $report -PathType Leaf) -or
        $json -cne [IO.File]::ReadAllText($report) -or $Hash -ne (Get-FileHash -LiteralPath $File.FullName).Hash) {
        throw 'Предыдущий урок не подтверждён. Выполни f2-session.ps1 -ImportOnly перед запуском.'
    }
    $dest = Join-Path $archive "raw-$Hash.lua"
    if (Test-Path -LiteralPath $dest) { $dest = Join-Path $archive "raw-$Hash-$([guid]::NewGuid()).lua" }
    [IO.File]::Move($File.FullName,$dest)
    if ($Hash -ne (Get-FileHash -LiteralPath $dest).Hash) { throw 'Архив F2 не прошёл проверку.' }
}
