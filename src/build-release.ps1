# Сборка дистрибутива «Пульс ПК»: один файл dist\PulsePC-Setup-<версия>.exe (+ .sha256, .sig и update.json рядом)
# и переносная версия dist\PulsePC-Portable-<версия>.zip (+ .sha256).
#
# Что внутри. Сборок две:
#   1) установленная программа — однофайловый PulsePC.exe БЕЗ распаковки библиотек (IncludeNativeLibrariesForSelfExtract=false):
#      рядом с ним лежат его библиотеки WPF (*_cor3.dll). Установщик кладёт их в папку установки, закрытую от записи для всех,
#      кроме администраторов. Так программа, которую автозапуск запускает с правами администратора, ничего не распаковывает
#      в %TEMP%\.net (туда может писать любая программа пользователя, и подменённая DLL выполнилась бы с правами администратора).
#   2) установщик — та же программа, однофайловая, с распаковкой (чтобы её можно было скачать одним файлом) и со встроенным
#      архивом PulsePC.app.zip из сборки 1. По имени «PulsePC-Setup…» она запускается как установщик; удаление — PulsePC.exe --uninstall.
#   3) переносная версия — файлы сборки 1 и portable.txt в архиве PulsePC-Portable-<версия>.zip: рядом с portable.txt программа
#      хранит историю и настройки в папке Data, автозапуск и «Установленные приложения» не трогает, сама не обновляется.
#
#   .\build-release.ps1              - дистрибутив в dist\ (требует прав администратора при запуске, как и программа; нужен ключ подписи)
#   .\build-release.ps1 -NoElevate   - то же без запроса прав, в папку -Out (только для проверки сборки, не для раздачи; подпись — если есть ключ)
#   .\build-release.ps1 -Notes 'Первое изменение', 'Второе'           - что нового (иначе строки из release-notes.txt рядом со скриптом)
#   .\build-release.ps1 -NewSigningKey                                - ОДИН РАЗ: создать ключ подписи и вписать открытую часть в Services\VersionCheck.cs
#   .\build-release.ps1 -Out <папка>                                  - сборка без ключа подписи (так собирает GitHub Actions, .github\workflows\build.yml)
#   .\build-release.ps1 -SignDir <папка>                              - подписать готовую сборку из GitHub Actions (без пересборки): .sig и подпись в update.json
#
# Подпись кода (Authenticode, SignPath Foundation) — в GitHub Actions, в два захода: установщик несёт программу внутри себя,
# поэтому сначала подписывается программа, из неё собираются установщик и переносная версия, потом подписывается установщик.
#   .\build-release.ps1 -Out <папка> -AppOnly                         - только программа (шаг 1): её файлы в <папка>, на подпись
#   .\build-release.ps1 -Out <папка> -AppDir <папка с программой>     - установщик и переносная версия из уже собранной (подписанной) программы
#   .\build-release.ps1 -Rehash <папка сборки>                        - после подписи установщика: заново .sha256 и sha256 в update.json
#
# Подпись обновлений.Закрытый ключ ECDSA P-256 лежит вне репозитория: %USERPROFILE%\.pulsepc\release-signing.key (другое место — -SigningKey).
# Подписывается текст «PulsePC-Setup\n<версия из 4 частей>\n<sha256 установщика>»; подпись (64 байта r||s, Base64) — в <файл>.sig.
# Программа новее 1.4.2 без верной подписи не обновляется. Выкладывать в выпуск GitHub все четыре файла: .exe, .exe.sha256, .exe.sig, update.json.
param([switch]$NoElevate, [string]$Out, [string[]]$Notes, [switch]$NewSigningKey, [string]$SignDir,
      [switch]$AppOnly, [string]$AppDir, [string]$Rehash,
      [string]$SigningKey = (Join-Path $env:USERPROFILE '.pulsepc\release-signing.key'))

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $here 'PulsePC.csproj'
$versionCheck = Join-Path $here 'Services\VersionCheck.cs'
$utf8 = New-Object System.Text.UTF8Encoding $false
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

# ------------------------------------------------------------------ ключ подписи

function Assert-KeyOutsideRepo([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    $repo = [IO.Path]::GetFullPath($here).TrimEnd('\') + '\'
    if ($full.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw "Ключ подписи не должен лежать в папке проекта: $full" }
    if ($full -match '\\OneDrive') { Write-Warning "Ключ подписи в папке OneDrive ($full) уходит в облако. Лучше %USERPROFILE%\.pulsepc." }
}

function Read-SigningKey([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    $j = Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($j.curve -ne 'nistP256' -or -not $j.d -or -not $j.x -or -not $j.y) { throw "Файл ключа $path испорчен." }
    $q = New-Object System.Security.Cryptography.ECPoint
    $q.X = [Convert]::FromBase64String($j.x)
    $q.Y = [Convert]::FromBase64String($j.y)
    $p = New-Object System.Security.Cryptography.ECParameters
    $p.Curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256
    $p.Q = $q
    $p.D = [Convert]::FromBase64String($j.d)
    return [pscustomobject]@{ Ecdsa = [System.Security.Cryptography.ECDsa]::Create($p); X = $j.x; Y = $j.y }
}

# Открытый ключ, встроенный в программу (Services\VersionCheck.cs).
function Get-EmbeddedKey {
    $text = [IO.File]::ReadAllText($versionCheck)
    $x = [regex]::Match($text, 'SigningKeyX = "([^"]*)"').Groups[1].Value
    $y = [regex]::Match($text, 'SigningKeyY = "([^"]*)"').Groups[1].Value
    return [pscustomobject]@{ X = $x; Y = $y }
}

if ($NewSigningKey) {
    Assert-KeyOutsideRepo $SigningKey
    if (Test-Path $SigningKey) { throw "Ключ уже есть: $SigningKey. Новый ключ сделает невозможным обновление уже выпущенных версий — старый не перезаписываю." }
    $dir = Split-Path -Parent $SigningKey
    New-Item -ItemType Directory $dir -Force | Out-Null
    $ec = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    $p = $ec.ExportParameters($true)
    $json = [ordered]@{ curve = 'nistP256'; d = [Convert]::ToBase64String($p.D); x = [Convert]::ToBase64String($p.Q.X); y = [Convert]::ToBase64String($p.Q.Y) } | ConvertTo-Json
    [IO.File]::WriteAllText($SigningKey, $json, $utf8)
    # Читать и менять файл ключа может только текущий пользователь.
    $acl = New-Object System.Security.AccessControl.FileSecurity
    $acl.SetAccessRuleProtection($true, $false)
    $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($me, 'FullControl', 'Allow')))
    Set-Acl -Path $SigningKey -AclObject $acl
    # Открытая часть — в программу.
    $text = [IO.File]::ReadAllText($versionCheck)
    $text = [regex]::Replace($text, '(SigningKeyX = ")[^"]*(")', '${1}' + [Convert]::ToBase64String($p.Q.X) + '${2}')
    $text = [regex]::Replace($text, '(SigningKeyY = ")[^"]*(")', '${1}' + [Convert]::ToBase64String($p.Q.Y) + '${2}')
    [IO.File]::WriteAllText($versionCheck, $text, $utf8)
    $check = Get-EmbeddedKey
    if ($check.X -ne [Convert]::ToBase64String($p.Q.X) -or $check.Y -ne [Convert]::ToBase64String($p.Q.Y)) { throw "Не удалось вписать открытый ключ в $versionCheck — впишите вручную." }
    Write-Host "Ключ подписи создан: $SigningKey"
    Write-Host "Открытый ключ вписан в Services\VersionCheck.cs:"
    Write-Host ("  X = " + $check.X)
    Write-Host ("  Y = " + $check.Y)
    Write-Host "Сделайте копию файла ключа на внешний носитель: без него новые версии нельзя будет подписать, и программа их не примет."
    return
}

# Подпись обновления: текст «PulsePC-Setup\n<версия из 4 частей>\n<sha256>», проверка встроенным в программу ключом. Base64 подписи.
function Sign-Setup($key, $embedded, [string]$version4, [string]$hash) {
    $message = [Text.Encoding]::UTF8.GetBytes("PulsePC-Setup`n$version4`n$hash")
    $sig = $key.Ecdsa.SignData($message, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    if ($sig.Length -ne 64) { throw "Подпись неожиданной длины ($($sig.Length) байт вместо 64)." }
    # Проверка открытым ключом, встроенным в программу, — так же, как её проверит программа.
    $pub = New-Object System.Security.Cryptography.ECParameters
    $pub.Curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256
    $pq = New-Object System.Security.Cryptography.ECPoint
    $pq.X = [Convert]::FromBase64String($embedded.X); $pq.Y = [Convert]::FromBase64String($embedded.Y)
    $pub.Q = $pq
    $verifier = [System.Security.Cryptography.ECDsa]::Create($pub)
    if (-not $verifier.VerifyData($message, $sig, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Подпись не проходит проверку встроенным ключом.' }
    return [Convert]::ToBase64String($sig)
}

function Version4([string]$ver) {
    $v = [version]$ver
    return '{0}.{1}.{2}.{3}' -f $v.Major, $v.Minor, [Math]::Max($v.Build, 0), [Math]::Max($v.Revision, 0)
}

# ------------------------------------------------------------------ подпись сборки из GitHub Actions
# Программу собирает GitHub из открытого кода; ключ подписи обновлений туда не попадает и остаётся на этом компьютере.
if ($SignDir) {
    $dir = [IO.Path]::GetFullPath($SignDir)
    $manifestPath = Join-Path $dir 'update.json'
    if (-not (Test-Path $manifestPath)) { throw "Нет $manifestPath — это не папка сборки." }
    $m = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ("$($m.url)" -notmatch '^PulsePC-Setup-[0-9][0-9.]*\.exe$') { throw "Неожиданное имя установщика в update.json: $($m.url)" }
    $target = Join-Path $dir $m.url
    $hash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne "$($m.sha256)".ToLowerInvariant()) { throw "SHA-256 установщика не совпадает с update.json." }
    $sumLine = (Get-Content "$target.sha256" -Raw -Encoding UTF8).Trim()
    if (-not $sumLine.StartsWith($hash)) { throw "SHA-256 установщика не совпадает с $($m.url).sha256." }
    $portable = Join-Path $dir "PulsePC-Portable-$($m.version).zip"
    if (-not (Test-Path $portable)) { throw "Нет переносной версии $portable." }
    $pSum = (Get-Content "$portable.sha256" -Raw -Encoding UTF8).Trim()
    if (-not $pSum.StartsWith((Get-FileHash $portable -Algorithm SHA256).Hash.ToLowerInvariant())) { throw "SHA-256 переносной версии не совпадает с .sha256." }

    Assert-KeyOutsideRepo $SigningKey
    $key = Read-SigningKey $SigningKey
    if (-not $key) { throw "Нет ключа подписи $SigningKey." }
    $embedded = Get-EmbeddedKey
    if ($embedded.X -ne $key.X -or $embedded.Y -ne $key.Y) { throw "Открытый ключ в Services\VersionCheck.cs не совпадает с $SigningKey." }

    $sigB64 = Sign-Setup $key $embedded (Version4 $m.version) $hash
    [IO.File]::WriteAllText("$target.sig", "$sigB64`n", $utf8)
    $manifest = [ordered]@{ version = "$($m.version)"; url = "$($m.url)"; sha256 = $hash; date = "$($m.date)"; notes = @($m.notes); sig = $sigB64 }
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 3), $utf8)
    Write-Host "Подписано: $($m.url) (версия $(Version4 $m.version)), подпись — в $($m.url).sig и update.json"
    return
}

# ------------------------------------------------------------------ контрольные суммы после подписи кода
# Подпись Authenticode меняет файл установщика: его .sha256 и sha256 в update.json считаются заново. Подпись обновления (.sig)
# делается по сумме — старая к новому файлу не подходит и удаляется (владелец подписывает потом: -SignDir).
if ($Rehash) {
    $dir = [IO.Path]::GetFullPath($Rehash)
    $manifestPath = Join-Path $dir 'update.json'
    if (-not (Test-Path $manifestPath)) { throw "Нет $manifestPath — это не папка сборки." }
    $m = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ("$($m.url)" -notmatch '^PulsePC-Setup-[0-9][0-9.]*\.exe$') { throw "Неожиданное имя установщика в update.json: $($m.url)" }
    $target = Join-Path $dir $m.url
    $hash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$target.sha256", "$hash  $($m.url)`n", $utf8)
    Remove-Item "$target.sig" -ErrorAction SilentlyContinue
    $manifest = [ordered]@{ version = "$($m.version)"; url = "$($m.url)"; sha256 = $hash; date = "$($m.date)"; notes = @($m.notes) }
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 3), $utf8)
    Write-Host "Контрольная сумма $($m.url) после подписи: $hash"
    return
}

# ------------------------------------------------------------------ сборка

if (($AppOnly -or $AppDir) -and -not $Out) { throw '-AppOnly и -AppDir — только вместе с -Out (сборка для GitHub Actions).' }
if ($AppOnly -and $AppDir) { throw '-AppOnly и -AppDir вместе не используются.' }

$version =([xml](Get-Content $proj -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'В PulsePC.csproj не указана версия (<Version>).' }
$version4 = Version4 $version

# Подпись: для дистрибутива обязательна, ключ должен совпадать со встроенным в программу.
Assert-KeyOutsideRepo $SigningKey
$key = Read-SigningKey $SigningKey
$embedded = Get-EmbeddedKey
$release = -not ($NoElevate -or $Out)
if ($release -and -not $key) { throw "Нет ключа подписи $SigningKey. Один раз выполните: .\build-release.ps1 -NewSigningKey" }
if ($key -and ($embedded.X -ne $key.X -or $embedded.Y -ne $key.Y)) {
    throw "Открытый ключ в Services\VersionCheck.cs не совпадает с $SigningKey — программа отвергла бы такую подпись."
}

# Свои промежуточные папки: не мешаем обычной сборке (PulsePC-build) и не тащим манифест прав из другого режима.
$mode = if ($NoElevate) { 'noelevate' } else { 'release' }
$artifacts = Join-Path $env:LOCALAPPDATA "PulsePC-release\$mode"
# Фоновый компилятор (VBCSCompiler, узлы MSBuild) держит файлы прошлой сборки: если папка не удалится целиком,
# в сборку попадёт старый код разметки (ошибки «имя … не существует» для новых элементов окна).
dotnet build-server shutdown 2>&1 | Out-Null
Remove-Item $artifacts -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path $artifacts) {
    $artifacts = Join-Path $env:LOCALAPPDATA ("PulsePC-release\$mode-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Write-Host "Прошлая сборка занята — собираю в новую папку $artifacts"
}

function Publish([string]$name, [bool]$extractNatives, [bool]$compress, [string[]]$more) {
    $out = Join-Path $artifacts "$name-out"
    $props = @(
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        "-p:IncludeNativeLibrariesForSelfExtract=$($extractNatives.ToString().ToLowerInvariant())",
        "-p:EnableCompressionInSingleFile=$($compress.ToString().ToLowerInvariant())",
        "-p:PublishReadyToRun=$((-not $compress).ToString().ToLowerInvariant())",
        '-p:DebugType=none',
        # Обрезку не включаем: WPF и Windows Forms её не поддерживают.
        '-p:PublishTrimmed=false',
        "-p:ArtifactsPath=$(Join-Path $artifacts $name)",
        '-o', $out, '--nologo', '-v', 'q'
    )
    if ($NoElevate) { $props += '-p:NoElevate=true' }
    if ($more) { $props += $more }
    dotnet publish $proj @props | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish ($name) завершился с кодом $LASTEXITCODE" }
    if (-not (Test-Path (Join-Path $out 'PulsePC.exe'))) { throw "Нет $out\PulsePC.exe" }
    return $out
}

# 1. Установленная программа: exe и библиотеки рядом, ничего не распаковывается при запуске.
Write-Host "Пульс ПК $version — программа для установки ($mode)…"
# Без сжатия внутри exe и с готовым кодом: на диске больше (187 вместо 74 МБ), зато в памяти на ~90 МБ меньше и окно открывается
# на треть быстрее (замер 24.11.2026). Установщик и архив сжаты сами.
if ($AppDir) {
    # Программа уже собрана (шаг -AppOnly) и подписана — берём её файлы как есть.
    $appOut = [IO.Path]::GetFullPath($AppDir)
    if (-not (Test-Path (Join-Path $appOut 'PulsePC.exe'))) { throw "Нет $appOut\PulsePC.exe" }
    New-Item -ItemType Directory $artifacts -Force | Out-Null      # обычно её создаёт сборка программы, здесь её нет
    Write-Host "  программа из $appOut"
} else {
    $appOut = Publish 'app' $false $false @()
}
$appFiles = @(Get-ChildItem $appOut -File | Where-Object { $_.Extension -in '.exe', '.dll' })
$other = @(Get-ChildItem $appOut -File | Where-Object { $_.Extension -notin '.exe', '.dll' })
if ($other) { Write-Warning ("В установленную программу не входят файлы: " + ($other.Name -join ', ')) }
foreach ($f in $appFiles) { if ($f.Name -notmatch '^[A-Za-z0-9._-]+\.(exe|dll)$') { throw "Имя файла $($f.Name) установщик не примет." } }
Write-Host ("  файлы: " + (($appFiles | ForEach-Object { $_.Name }) -join ', '))

if ($AppOnly) {
    New-Item -ItemType Directory $Out -Force | Out-Null
    foreach ($f in $appFiles) { Copy-Item $f.FullName (Join-Path $Out $f.Name) -Force }
    Write-Host "Программа для подписи: $Out"
    return
}

try { Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop } catch { }
try { Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop } catch { }
$payload = Join-Path $artifacts 'PulsePC.app.zip'
$zip = [IO.Compression.ZipFile]::Open($payload, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($f in $appFiles) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $f.Name, [IO.Compression.CompressionLevel]::Optimal) }
} finally { $zip.Dispose() }

# 2. Установщик: один файл, внутри — архив из шага 1.
Write-Host "Пульс ПК $version — установщик…"
$publish = Publish 'setup' $true $true @("-p:AppPayload=$payload")
$exe = Join-Path $publish 'PulsePC.exe'
$extra = Get-ChildItem $publish -File | Where-Object { $_.Name -ne 'PulsePC.exe' }
if ($extra) { Write-Warning ("Кроме exe в публикации установщика лежат файлы: " + ($extra.Name -join ', ')) }

if (-not $release) {
    $dir = if ($Out) { $Out } else { Join-Path $artifacts 'check' }
    New-Item -ItemType Directory $dir -Force | Out-Null
    $target = Join-Path $dir "PulsePC-Setup-$version.exe"
} else {
    $dist = Join-Path $here 'dist'
    New-Item -ItemType Directory $dist -Force | Out-Null
    $target = Join-Path $dist "PulsePC-Setup-$version.exe"
}
Copy-Item $exe $target -Force
$mb = (Get-Item $target).Length / 1MB
Write-Host ("Готово: {0}  ({1:N1} МБ)" -f $target, $mb)

# Обновление программы: контрольная сумма, подпись и манифест рядом с установщиком (UTF-8 без BOM).
$name = Split-Path $target -Leaf
$hash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$target.sha256", "$hash  $name`n", $utf8)

$sigB64 = $null
if ($key) {
    $sigB64 = Sign-Setup $key $embedded $version4 $hash
    [IO.File]::WriteAllText("$target.sig", "$sigB64`n", $utf8)
    Write-Host "Подпись: $name.sig (версия $version4)"
} else {
    Remove-Item "$target.sig" -ErrorAction SilentlyContinue
    Write-Warning "Без подписи: ключа $SigningKey нет. Программа новее 1.4.2 такой установщик не примет."
}

$noteList = @()
if ($Notes) { $noteList = @($Notes | ForEach-Object { "$_".Trim() } | Where-Object { $_ }) }
else {
    $notesFile = Join-Path $here 'release-notes.txt'
    if (Test-Path $notesFile) { $noteList = @(Get-Content $notesFile -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
}
# ------------------------------------------------------------------ переносная версия
# Те же файлы, что ставит установщик (сборка 1), в папке PulsePC-Portable архива, и portable.txt рядом с программой.
# Подписи нет: переносная версия не обновляется сама (раздел «Обновление программы» даёт ссылку на страницу выпусков).
function New-PortableZip([System.IO.FileInfo[]]$files, [string]$zipPath, [string]$ver) {
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $bom = New-Object System.Text.UTF8Encoding $true
    $z = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, "PulsePC-Portable/$($f.Name)", [IO.Compression.CompressionLevel]::Optimal) }
        $texts = [ordered]@{
            'portable.txt' = "Пульс ПК $ver — переносная версия.`r`n`r`n" +
                "Этот файл включает переносной режим: история, настройки и журнал программы хранятся в папке Data рядом с ней.`r`n" +
                "Автозапуск и запись в «Установленных приложениях» программа не создаёт. Новые версии ставятся вручную: скачайте`r`n" +
                "PulsePC-Portable-<версия>.zip со страницы https://github.com/Arman715/pulse-pc/releases и распакуйте поверх этой папки —`r`n" +
                "папка Data с историей и настройками останется. Если удалить этот файл, программа будет хранить данные как установленная.`r`n`r`n" +
                "Pulse PC $ver — portable version.`r`n`r`n" +
                "This file turns on portable mode: the program keeps its history, settings and log in the Data folder next to it.`r`n" +
                "It does not add itself to startup or to Installed apps. New versions are installed manually: download`r`n" +
                "PulsePC-Portable-<version>.zip from https://github.com/Arman715/pulse-pc/releases and unpack it over this folder —`r`n" +
                "the Data folder with history and settings stays. Delete this file and the program stores data like the installed one.`r`n"
            'THIRD-PARTY.txt' = "Пульс ПК использует сторонний компонент:`r`n`r`n" +
                "PresentMon — Intel Corporation, лицензия MIT. Встроен в программу и распаковывается при первой записи кадров.`r`n" +
                "Исходный код: https://github.com/GameTechDev/PresentMon`r`n"
        }
        foreach ($k in $texts.Keys) {
            $w = New-Object IO.StreamWriter(($z.CreateEntry("PulsePC-Portable/$k")).Open(), $bom)
            try { $w.Write($texts[$k]) } finally { $w.Dispose() }
        }
    } finally { $z.Dispose() }
}
$portable = Join-Path (Split-Path $target -Parent) "PulsePC-Portable-$version.zip"
New-PortableZip $appFiles $portable $version
$portableHash = (Get-FileHash $portable -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$portable.sha256", "$portableHash  $(Split-Path $portable -Leaf)`n", $utf8)
Write-Host ("Переносная версия: {0}  ({1:N1} МБ)" -f $portable, ((Get-Item $portable).Length / 1MB))

$manifest = [ordered]@{ version = "$version"; url = $name; sha256 = $hash; date = (Get-Date -Format 'yyyy-MM-dd'); notes = $noteList }
if ($sigB64) { $manifest.sig = $sigB64 }
$manifestPath = Join-Path (Split-Path $target -Parent) 'update.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 3), $utf8)
Write-Host "SHA-256: $hash"
Write-Host "Для обновления рядом: $name.sha256, $name.sig и update.json"
if ($release) {
    Write-Host ""
    Write-Host "Выпуск на GitHub (четыре файла обновления и переносная версия):"
    Write-Host "  gh release create v$version `"$target`" `"$target.sha256`" `"$target.sig`" `"$manifestPath`" `"$portable`" `"$portable.sha256`" --repo Arman715/pulse-pc --title `"Пульс ПК $version`" --notes-file release-notes.txt"
}
