param(
    [string]$RepoName = "WirelessBatteryMonitor",
    [string]$ReleaseNotes = "",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csprojPath = Join-Path $root "src\WirelessBatteryMonitor\WirelessBatteryMonitor.csproj"
$updateSvcPath = Join-Path $root "src\WirelessBatteryMonitor\Services\UpdateService.cs"

# Extract version from .csproj
[xml]$projXml = Get-Content $csprojPath -Raw -Encoding UTF8
$version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
if (-not $version) { throw "Cannot read <Version> from $csprojPath" }
$tag = "v$version"

Write-Host "=== Wireless Device Battery Monitor $tag -> GitHub Publisher (TLS 1.2) ===" -ForegroundColor Cyan

# Acquire GitHub Personal Access Token securely (never echoed, never stored in git config)
$token = $env:GITHUB_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    Write-Host ""
    Write-Host "Нужен GitHub Personal Access Token (с правом 'repo')." -ForegroundColor Yellow
    Write-Host "Создать за 10 секунд: https://github.com/settings/tokens/new?scopes=repo&description=WirelessBatteryMonitor" -ForegroundColor Cyan
    Write-Host ""
    $sec = Read-Host -Prompt "Вставьте GitHub Token (ввод скрыт)" -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { $token = [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr).Trim() }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}
if ([string]::IsNullOrWhiteSpace($token)) {
    throw "Токен не введён."
}

$headers = @{
    Authorization = "Bearer $token"
    Accept        = "application/vnd.github+json"
    "User-Agent"  = "WirelessBatteryMonitor-Publisher/$version"
}

function Invoke-GitHubApiWithRetry {
    param(
        [string]$Uri,
        [string]$Method = "Get",
        [byte[]]$Body = $null,
        [int]$Retries = 10
    )
    for ($i = 1; $i -le $Retries; $i++) {
        try {
            $params = @{ Uri = $Uri; Headers = $headers; Method = $Method; TimeoutSec = 25 }
            if ($Body) {
                $params.Body = $Body
                $params.ContentType = "application/json; charset=utf-8"
            }
            return Invoke-RestMethod @params
        } catch {
            $resp = $_.Exception.Response
            if ($resp -and ([int]$resp.StatusCode -in @(401, 403, 404, 422))) { throw }
            if ($i -eq $Retries) { throw }
            Write-Host "  Повторная попытка ($i/$Retries) для $Uri..." -ForegroundColor Yellow
            Start-Sleep -Seconds ([Math]::Min($i * 2, 6))
        }
    }
}

Write-Host "`n[1/6] Проверка аккаунта GitHub (TLS 1.2)..." -ForegroundColor Green
$user = Invoke-GitHubApiWithRetry -Uri "https://api.github.com/user" -Method Get
$owner = $user.login
$userId = $user.id
$fullRepo = "$owner/$RepoName"
$noreplyEmail = "$userId+$owner@users.noreply.github.com"
Write-Host "Авторизован как: $owner (репозиторий: $fullRepo)" -ForegroundColor Cyan

Write-Host "`n[2/6] Прописываем репозиторий '$fullRepo' в автообновлятель UpdateService.cs..." -ForegroundColor Green
$updContent = [System.IO.File]::ReadAllText($updateSvcPath, [System.Text.Encoding]::UTF8)
$updNew = [regex]::Replace(
    $updContent,
    'public const string DefaultGitHubRepository = "[^"]*";',
    "public const string DefaultGitHubRepository = ""$fullRepo"";")
if ($updNew -ne $updContent) {
    [System.IO.File]::WriteAllText($updateSvcPath, $updNew, [System.Text.Encoding]::UTF8)
}

if (-not $SkipBuild) {
    Write-Host "`n[3/6] Сборка релиза $tag, прогон тестов и сборка установщика..." -ForegroundColor Green
    & (Join-Path $root "build.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с ошибкой." }
} else {
    Write-Host "`n[3/6] Пропуск сборки (-SkipBuild), используем готовые файлы из dist\..." -ForegroundColor Yellow
}

$setupPath = Join-Path $root "dist\WirelessBatteryMonitor-Setup-$version.exe"
$exePath = Join-Path $root "dist\WirelessBatteryMonitor.exe"
if (-not (Test-Path $setupPath)) { throw "Не найден установщик: $setupPath" }
if (-not (Test-Path $exePath)) { throw "Не найден EXE: $exePath" }

Write-Host "`n[4/6] Создание публичного репозитория $fullRepo на GitHub..." -ForegroundColor Green
$repoExists = $false
try {
    $null = Invoke-GitHubApiWithRetry -Uri "https://api.github.com/repos/$fullRepo" -Method Get
    $repoExists = $true
    Write-Host "Репозиторий $fullRepo уже существует — используем его." -ForegroundColor Yellow
} catch {
    $repoExists = $false
}

if (-not $repoExists) {
    $createBody = @{
        name        = $RepoName
        description = "Windows 10/11 Wireless Device Battery Monitor, Taskbar Widget, Device Configurator (DPI/RGB/Key Remaps), Named Profiles & Network Speed"
        private     = $false
        auto_init   = $false
    } | ConvertTo-Json -Compress
    $null = Invoke-GitHubApiWithRetry -Uri "https://api.github.com/user/repos" -Method Post -Body ([System.Text.Encoding]::UTF8.GetBytes($createBody))
    Write-Host "Создан публичный репозиторий: https://github.com/$fullRepo" -ForegroundColor Cyan
}

Write-Host "`n[5/6] Коммит и отправка исходного кода в ветку main (Git TLS 1.2)..." -ForegroundColor Green
function Invoke-Git {
    param([string[]]$GitArgs)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & git @GitArgs 2>&1 | ForEach-Object { Write-Host "  $_" }
        return $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
}

Push-Location $root
try {
    if (-not (Test-Path (Join-Path $root ".git"))) {
        $null = Invoke-Git @("init", "-b", "main")
    }
    $null = Invoke-Git @("config", "user.name", $owner)
    $null = Invoke-Git @("config", "user.email", $noreplyEmail)
    $null = Invoke-Git @("config", "http.sslVersion", "tlsv1.2")

    $remoteUrl = "https://github.com/$fullRepo.git"
    $remotes = @(& git remote)
    if ($remotes -notcontains "origin") {
        $null = Invoke-Git @("remote", "add", "origin", $remoteUrl)
    } else {
        $null = Invoke-Git @("remote", "set-url", "origin", $remoteUrl)
    }

    $null = Invoke-Git @("add", "-A")
    $status = & git status --porcelain
    if ($status) {
        $code = Invoke-Git @("commit", "-m", "Release $tag")
        if ($code -ne 0) { throw "git commit failed." }
    } else {
        Write-Host "Нет новых изменений для коммита." -ForegroundColor Yellow
    }

    $null = Invoke-Git @("tag", "-f", $tag)

    $basicAuth = [Convert]::ToBase64String([System.Text.Encoding]::ASCII.GetBytes("x-access-token:$token"))
    $gitCommon = @("-c", "http.sslVersion=tlsv1.2", "-c", "http.version=HTTP/1.1", "-c", "http.extraHeader=Authorization: Basic $basicAuth")

    $mainPushed = $false
    for ($p = 1; $p -le 12; $p++) {
        $c1 = Invoke-Git ($gitCommon + @("push", "-u", "origin", "main", "--force-with-lease"))
        if ($c1 -eq 0) { $mainPushed = $true; break }
        Write-Host "  Повтор git push main ($p/12)..." -ForegroundColor Yellow
        Start-Sleep -Seconds 2
    }
    if (-not $mainPushed) { throw "Не удалось выполнить git push main." }

    $tagPushed = $false
    for ($p = 1; $p -le 12; $p++) {
        $c2 = Invoke-Git ($gitCommon + @("push", "origin", "refs/tags/$tag", "--force"))
        if ($c2 -eq 0) { $tagPushed = $true; break }
        Write-Host "  Повтор git push tag $tag ($p/12)..." -ForegroundColor Yellow
        Start-Sleep -Seconds 2
    }
    if (-not $tagPushed) { throw "Не удалось выполнить git push tag $tag." }
} finally {
    Pop-Location
}

Write-Host "`n[6/6] Публикация GitHub Release $tag и загрузка установщика..." -ForegroundColor Green
if ([string]::IsNullOrWhiteSpace($ReleaseNotes)) {
    $ReleaseNotes = @"
## Wireless Device Battery Monitor $tag

### Что нового в $tag — новая вкладка «RGB Подсветка ПК» 🌈
- **Полноценный центр управления RGB-подсветкой компьютера (`Ctrl+6`)** для материнской платы, корпусных кулеров ARGB, СЖО, оперативной памяти, видеокарты и LED-лент на абсолютно любом ПК:
  - **Универсальный движок OpenRGB SDK (1000+ устройств)**: встроенный нативный TCP-клиент (`v0..v4`, совместим с OpenRGB 0.7–1.1+) с установкой официального OpenRGB и запуском в фоне **в 1 клик** (поддержка **ASUS Aura, MSI Mystic Light, Gigabyte RGB Fusion 2.0, ASRock Polychrome, Corsair iCUE/Commander, NZXT, Lian Li Uni Hub, Razer Chroma ARGB, Cooler Master, DeepCool, Thermaltake, RGB ОЗУ Kingston/G.Skill/ADATA/Crucial/Corsair и видеокарт NVIDIA/AMD**).
  - **Windows 11 Dynamic Lighting (`LampArray`)**: прямое управление всеми совместимыми корпусами, платами, ARGB-хабами и периферией без дополнительных драйверов и прав администратора.
  - **Прямой USB HID ARGB**: встроенное управление популярными USB-контроллерами (ASUS Aura USB, Gigabyte Fusion 2.0, Razer Chroma ARGB, NZXT RGB & Fan Controller) с автоматической защитой от конфликтов с OpenRGB.
- **12 живых эффектов + синхронизация всего ПК**: Статический цвет, Плавное дыхание, Радужная волна, Смена спектра, Градиент (2 цвета), Бегущая комета, Звёздные искры, **Цветомузыка** (реакция на звук CoreAudio), **Температура ПК**, **Амбилайт экрана**, Северное сияние и **Ночной режим (Выкл в 1 клик)**.
- **Полный контроль каждого устройства и зоны**:
  - Живой 24-диодный ARGB-предпросмотр в реальном времени, палитра оттенков (Hue/Saturation/HEX), 14 быстрых цветов, 8 встроенных дизайнерских сцен + сохранение своих пресетов.
  - Индивидуальная настройка каждого контроллера отдельно от общей синхронизации, переключение **аппаратных режимов** с сохранением во встроенную память контроллера (`Save to Flash`) и **настройка количества светодиодов в ARGB-зонах** (для цепочек корпусных кулеров и лент).
  - Диагностика RGB-железа ПК (материнская плата, видеокарта, ОЗУ, USB-контроллеры) и автовосстановление подсветки при запуске Windows.

### Также в приложении
- **Кастомизация Windows 11 (`Ctrl+7`) 🎨**: все 5 стилей `LiquidGlass 2` / `WindowGlass` / `Taskbar Dock Animation` / `File Explorer LiquidGlass + Blur` в 1 клик на базе Windhawk.
- **Зима на рабочем столе ❄️ (60+ FPS, строго за окнами)**: падающий снег за окнами, сугробы на окнах и панели задач, снежки/снеговики, варежка/лопата, красный зимний курсор, гирлянды, 5 снегоуборщиков и живые обои.
- **Точный заряд периферии**, **Аудиоцентр Windows 11**, **калибровка стиков любых геймпадов** (беспроводных и проводных), **быстрый QR-код** по ПКМ, **временные заметки поверх окон и игр с таймерами**, DPI / профили и скорость интернета в Taskbar.

### Файлы
- **WirelessBatteryMonitor-Setup-$version.exe** — установщик Windows (рекомендуется, поддерживает автообновление).
- **WirelessBatteryMonitor.exe** — автономная портативная версия (не требует .NET Runtime).
"@
}

$release = $null
try {
    $release = Invoke-GitHubApiWithRetry -Uri "https://api.github.com/repos/$fullRepo/releases/tags/$tag" -Method Get
    Write-Host "Релиз $tag уже существует — обновляем файлы..." -ForegroundColor Yellow
} catch {
    $relBody = @{
        tag_name   = $tag
        name       = "Wireless Device Battery Monitor $tag"
        body       = $ReleaseNotes
        draft      = $false
        prerelease = $false
    } | ConvertTo-Json -Compress
    $release = Invoke-GitHubApiWithRetry -Uri "https://api.github.com/repos/$fullRepo/releases" -Method Post -Body ([System.Text.Encoding]::UTF8.GetBytes($relBody))
}

$uploadBase = ($release.upload_url -replace '\{\?name,label\}$', '')

Add-Type -AssemblyName System.Net.Http
$httpClient = New-Object System.Net.Http.HttpClient
$httpClient.Timeout = [TimeSpan]::FromMinutes(10)
$httpClient.DefaultRequestHeaders.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", $token)
$httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("WirelessBatteryMonitor-Publisher/$version")
$httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json")

try {
    foreach ($filePath in @($setupPath, $exePath)) {
        $fileName = [System.IO.Path]::GetFileName($filePath)
        # Delete existing asset with same name if re-uploading
        if ($release.assets) {
            foreach ($a in $release.assets) {
                if ($a.name -eq $fileName) {
                    Invoke-GitHubApiWithRetry -Uri "https://api.github.com/repos/$fullRepo/releases/assets/$($a.id)" -Method Delete | Out-Null
                }
            }
        }

        $sizeMb = [math]::Round((Get-Item $filePath).Length / 1MB, 2)
        Write-Host "  Загрузка $fileName ($sizeMb МБ)..." -ForegroundColor Cyan
        $uploaded = $false
        for ($attempt = 1; $attempt -le 8; $attempt++) {
            $fs = [System.IO.File]::OpenRead($filePath)
            try {
                $content = New-Object System.Net.Http.StreamContent($fs)
                $content.Headers.ContentType = New-Object System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream")
                $uploadUrl = "$uploadBase`?name=$([Uri]::EscapeDataString($fileName))"
                $resp = $httpClient.PostAsync($uploadUrl, $content).GetAwaiter().GetResult()
                if ($resp.IsSuccessStatusCode) {
                    Write-Host "  OK: $fileName загружен." -ForegroundColor Green
                    $uploaded = $true
                    break
                }
                $errBody = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                if ($attempt -eq 8) { throw "Ошибка загрузки $fileName (HTTP $([int]$resp.StatusCode)): $errBody" }
                Write-Host "  Повтор загрузки ($attempt/8): HTTP $([int]$resp.StatusCode)..." -ForegroundColor Yellow
            } catch {
                if ($attempt -eq 8) { throw }
                Write-Host "  Повтор загрузки ($attempt/8): $($_.Exception.Message)" -ForegroundColor Yellow
            } finally {
                $fs.Dispose()
            }
            Start-Sleep -Seconds 3
        }
        if (-not $uploaded) { throw "Не удалось загрузить $fileName" }
    }
} finally {
    $httpClient.Dispose()
}

Write-Host "`nГотово! Проект и релиз $tag опубликованы на GitHub:" -ForegroundColor Green
Write-Host "  Репозиторий: https://github.com/$fullRepo" -ForegroundColor Cyan
Write-Host "  Релиз:       https://github.com/$fullRepo/releases/tag/$tag" -ForegroundColor Cyan
Write-Host "  Все последующие релизы автоматически появятся в приложении с кнопкой «Обновить сейчас»!" -ForegroundColor Green
