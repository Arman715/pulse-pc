# Сборка «Пульт Пульс ПК» для Android без Gradle: aapt2 → javac → d8 → zipalign → apksigner.
# Нужны JDK 17 и Android SDK (platforms;android-35, build-tools;35.0.0) в C:\Users\khand\.tools\android.
# Ключ подписи — C:\Users\khand\.tools\android\keys\pulse-remote.jks (вне репозитория). Им же подписываются обновления:
# потеряете — новую версию нельзя будет поставить поверх старой.
param([string]$Out = 'C:\Users\khand\.tools\android\out')
# Не 'Stop': Windows PowerShell 5 считает ошибкой любую строку инструментов в stderr (например, «Note» от javac).
# Сбой ловится по коду возврата после каждого шага.
$ErrorActionPreference = 'Continue'
$A = 'C:\Users\khand\.tools\android'
$env:JAVA_HOME = "$A\jdk"
$bt = "$A\sdk\build-tools\35.0.0"
$jar = "$A\sdk\platforms\android-35\android.jar"
$ks = "$A\keys\pulse-remote.jks"
if (-not (Test-Path $jar)) { throw "Нет $jar — поставьте платформу Android 35" }
$w = "$Out\work"
Remove-Item $w -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$w\res", "$w\gen", "$w\classes", "$w\dex" | Out-Null
# aapt2 не понимает кириллицу в пути (папка «Оптимизация»): проект копируется в рабочую папку с латинским путём.
$p = "$A\work\project"
Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $p | Out-Null
Copy-Item "$PSScriptRoot\AndroidManifest.xml" $p
Copy-Item "$PSScriptRoot\res" $p -Recurse
Copy-Item "$PSScriptRoot\src" $p -Recurse

& "$bt\aapt2.exe" compile --dir "$p\res" -o "$w\res\res.zip"; if ($LASTEXITCODE) { throw 'aapt2 compile' }
& "$bt\aapt2.exe" link -I $jar --manifest "$p\AndroidManifest.xml" -o "$w\base.apk" --java "$w\gen" "$w\res\res.zip" --min-sdk-version 26 --target-sdk-version 35   # versionCode и versionName берутся из AndroidManifest.xml (флагов здесь нет)
if ($LASTEXITCODE) { throw 'aapt2 link' }
$src = Get-ChildItem "$p\src", "$w\gen" -Recurse -Filter *.java | ForEach-Object FullName
& "$A\jdk\bin\javac.exe" -encoding UTF-8 --release 11 -classpath $jar -d "$w\classes" @src; if ($LASTEXITCODE) { throw 'javac' }
$classes = Get-ChildItem "$w\classes" -Recurse -Filter *.class | ForEach-Object FullName
& "$bt\d8.bat" --release --min-api 26 --lib $jar --output "$w\dex" @classes; if ($LASTEXITCODE) { throw 'd8' }
Copy-Item "$w\base.apk" "$w\unsigned.apk"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open("$w\unsigned.apk", 'Update')
[System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$w\dex\classes.dex", 'classes.dex') | Out-Null
$zip.Dispose()
& "$bt\zipalign.exe" -f -p 4 "$w\unsigned.apk" "$w\aligned.apk"; if ($LASTEXITCODE) { throw 'zipalign' }
if (-not (Test-Path $ks)) {
    New-Item -ItemType Directory -Force (Split-Path $ks) | Out-Null
    $pass = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ })
    Set-Content -Path "$ks.pass" -Value $pass -NoNewline -Encoding ascii
    & "$A\jdk\bin\keytool.exe" -genkeypair -keystore $ks -storepass $pass -keypass $pass -alias pulse -keyalg RSA -keysize 3072 -validity 10000 -dname "CN=Pulse PC Remote" 2>&1 | Out-Null
}
$pass = Get-Content "$ks.pass" -Raw
New-Item -ItemType Directory -Force $Out | Out-Null
& "$bt\apksigner.bat" sign --ks $ks --ks-pass "pass:$pass" --ks-key-alias pulse --out "$Out\PulsePC-Remote.apk" "$w\aligned.apk"; if ($LASTEXITCODE) { throw 'apksigner' }
& "$bt\apksigner.bat" verify "$Out\PulsePC-Remote.apk"; if ($LASTEXITCODE) { throw 'apksigner verify' }
$h = (Get-FileHash "$Out\PulsePC-Remote.apk").Hash.ToLower()
Write-Host "Готово: $Out\PulsePC-Remote.apk ($([math]::Round((Get-Item "$Out\PulsePC-Remote.apk").Length / 1KB)) КБ), SHA-256 $h"
