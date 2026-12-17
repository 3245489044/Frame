<#
.SYNOPSIS
    启动 LlmGate（LLM API 观测与拦截代理）—— 薄转发到 CallCenter.Host --llm-gate。
.DESCRIPTION
    唯一入口 = Frame\Invoke\Invoke-Frame.ps1 -Action llm-gate。
    客户端把 OpenAI 兼容 BaseUrl 指向 http://127.0.0.1:8790，即可被逐调用观测与拦截。
    阈值单源：Config\llm-gate\gate.json；价格表：Config\llm-gate\pricing.json。
.EXAMPLE
    Frame\Invoke\Invoke-Frame.ps1 -Action llm-gate -Mode enforce
.EXAMPLE
    Start-LlmGate.ps1 -Background -WaitSec 20
    后台启动并等待监听就绪；日志落在 <DataRoot>\llm-gate\logs\gate-*.log。
#>
[CmdletBinding()]
param(
    [int]$Port = 0,
    [string]$Listen = '',
    [string]$Upstream = '',
    [string]$Mode = '',
    [string]$Config = '',
    [string]$DataRoot = '',
    [string]$Pricing = '',
    [switch]$Background,
    [switch]$Restart,
    [int]$WaitSec = 15,
    [string]$LogDir = ''
)

$ErrorActionPreference = 'Stop'

function Find-RepoRoot {
    $dir = New-Object System.IO.DirectoryInfo $PSScriptRoot
    while ($null -ne $dir) {
        if ((Test-Path -LiteralPath (Join-Path $dir.FullName 'Frame')) -and
            (Test-Path -LiteralPath (Join-Path $dir.FullName 'Projects'))) {
            return $dir.FullName
        }
        $dir = $dir.Parent
    }
    return $null
}

function Resolve-GateDataRoot {
    param([string]$RepoRoot, [string]$DataRootOverride)
    if (-not [string]::IsNullOrWhiteSpace($DataRootOverride)) { return [System.IO.Path]::GetFullPath($DataRootOverride) }
    if (-not [string]::IsNullOrWhiteSpace($env:LLM_GATE_DATA_ROOT)) { return [System.IO.Path]::GetFullPath($env:LLM_GATE_DATA_ROOT) }
    if (-not [string]::IsNullOrWhiteSpace($env:WF_DATA_ROOT)) { return [System.IO.Path]::GetFullPath($env:WF_DATA_ROOT) }
    return (Join-Path $RepoRoot 'Data')
}

function Resolve-GateListen {
    param([string]$RepoRoot, [string]$ListenOverride, [int]$PortOverride, [string]$ConfigOverride, [string]$DataRootOverride)
    if (-not [string]::IsNullOrWhiteSpace($ListenOverride)) { return $ListenOverride.Trim() }
    if ($PortOverride -gt 0) { return "http://127.0.0.1:$PortOverride" }
    $dataRoot = Resolve-GateDataRoot -RepoRoot $RepoRoot -DataRootOverride $DataRootOverride
    $configPath = if (-not [string]::IsNullOrWhiteSpace($ConfigOverride)) {
        [System.IO.Path]::GetFullPath($ConfigOverride)
    } else {
        $writable = Join-Path (Join-Path $dataRoot 'llm-gate') 'gate.json'
        if (Test-Path -LiteralPath $writable) { $writable } else { Join-Path $RepoRoot 'Config\llm-gate\gate.json' }
    }
    if (Test-Path -LiteralPath $configPath) {
        try {
            $json = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if (-not [string]::IsNullOrWhiteSpace([string]$json.listen)) { return ([string]$json.listen).Trim() }
        } catch { }
    }
    return 'http://127.0.0.1:8790'
}

function Test-GateQuotaReady {
    param([string]$Url, [int]$TimeoutMs = 800)
    if ([string]::IsNullOrWhiteSpace($Url)) { return $false }
    $normalized = $Url.Trim()
    if ($normalized -notmatch '^[a-zA-Z][a-zA-Z0-9+.-]*://') { $normalized = 'http://' + $normalized }
    $handler = [System.Net.Http.SocketsHttpHandler]::new()
    $handler.UseProxy = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromMilliseconds($TimeoutMs)
    try {
        $response = $client.GetAsync($normalized.TrimEnd('/') + '/api/gate/quota').GetAwaiter().GetResult()
        return ($response.IsSuccessStatusCode)
    }
    catch { return $false }
    finally {
        $client.Dispose()
        $handler.Dispose()
    }
}

function Stop-ExistingGate {
    param([string]$Url, [string]$ExpectedExe)
    if (-not (Test-GateListening -Url $Url)) { return }
    $normalized = $Url.Trim()
    if ($normalized -notmatch '^[a-zA-Z][a-zA-Z0-9+.-]*://') { $normalized = 'http://' + $normalized }
    $uri = [System.Uri]::new($normalized)
    $port = if ($uri.IsDefaultPort) { if ($uri.Scheme -eq 'https') { 443 } else { 80 } } else { $uri.Port }
    $listeners = @(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue)
    $stopped = 0
    foreach ($listener in $listeners) {
        $proc = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
        if ($null -eq $proc) { continue }
        $path = $null
        try { $path = $proc.Path } catch { }
        if (-not [string]::IsNullOrWhiteSpace($path) -and
            [string]::Equals([System.IO.Path]::GetFullPath($path), [System.IO.Path]::GetFullPath($ExpectedExe), [System.StringComparison]::OrdinalIgnoreCase)) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            $stopped++
        }
    }
    if ($stopped -gt 0) {
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline -and (Test-GateListening -Url $Url)) { Start-Sleep -Milliseconds 200 }
        Write-Host ("[llm-gate] 已停止旧进程 {0} 个（port={1}）" -f $stopped, $port)
    }
    elseif (Test-GateListening -Url $Url) {
        throw ("端口 {0} 被非 {1} 进程占用，拒绝自动停止；请手工处理" -f $port, $ExpectedExe)
    }
}

function Test-GateListening {
    param([string]$Url, [int]$TimeoutMs = 250)
    $normalized = $Url.Trim()
    if ($normalized -notmatch '^[a-zA-Z][a-zA-Z0-9+.-]*://') { $normalized = 'http://' + $normalized }
    try {
        $uri = [System.Uri]::new($normalized)
        $port = if ($uri.IsDefaultPort) { if ($uri.Scheme -eq 'https') { 443 } else { 80 } } else { $uri.Port }
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $task = $client.ConnectAsync($uri.Host, $port)
            return ($task.Wait($TimeoutMs) -and $client.Connected)
        }
        finally { $client.Dispose() }
    } catch { return $false }
}

function Quote-ProcessArg {
    param([string]$Value)
    if ($Value -match '[\s"]') { return '"' + ($Value -replace '"', '\"') + '"' }
    return $Value
}

try {
    $repoRoot = Find-RepoRoot
    if (-not $repoRoot) { throw '无法定位仓库根（需同时含 Frame 与 Projects）。' }

    $configuration = if ($env:WF_BUILD_CONFIGURATION) { $env:WF_BUILD_CONFIGURATION } else { 'Debug' }
    $hostExe = Join-Path $repoRoot ("Frame\CallCenter\BuildOutput\{0}\CallCenter.Host.exe" -f $configuration)
    if (-not (Test-Path -LiteralPath $hostExe)) {
        throw "未找到 $hostExe。请先构建 CallCenter（Invoke-Frame.ps1 -Action build -Stage run -Project Frame\CallCenter）。"
    }

    $argList = @('--llm-gate')
    if ($Port -gt 0) { $argList += @('--port', [string]$Port) }
    if ($Listen) { $argList += @('--listen', $Listen) }
    if ($Upstream) { $argList += @('--upstream', $Upstream) }
    if ($DataRoot) { $argList += @('--data-root', $DataRoot) }
    if ($Config) { $argList += @('--config', $Config) }
    if ($Pricing) { $argList += @('--pricing', $Pricing) }

    # dev/locked 属其它动作的 -Mode 取值；对 llm-gate 视为「未指定」，交 gate.json。
    $effectiveMode = $Mode
    if ($effectiveMode -in @('dev', 'locked')) { $effectiveMode = '' }
    if ($effectiveMode) { $argList += @('--mode', $effectiveMode) }

    $backgroundListenUrl = Resolve-GateListen -RepoRoot $repoRoot -ListenOverride $Listen -PortOverride $Port `
        -ConfigOverride $Config -DataRootOverride $DataRoot
    if ($Restart) {
        Stop-ExistingGate -Url $backgroundListenUrl -ExpectedExe $hostExe
    }

    if ($Background) {
        $listenUrl = $backgroundListenUrl
        if (Test-GateListening -Url $listenUrl) {
            if (-not (Test-GateQuotaReady -Url $listenUrl -TimeoutMs 1200)) {
                throw ("端口已有监听但 /api/gate/quota 不可用：{0}；如需重启请加 -Restart" -f $listenUrl)
            }
            Write-Host ("[llm-gate] 已在运行：{0}" -f $listenUrl)
            exit 0
        }

        $effectiveDataRoot = Resolve-GateDataRoot -RepoRoot $repoRoot -DataRootOverride $DataRoot
        $logRoot = if (-not [string]::IsNullOrWhiteSpace($LogDir)) { [System.IO.Path]::GetFullPath($LogDir) } `
            else { Join-Path (Join-Path $effectiveDataRoot 'llm-gate') 'logs' }
        New-Item -ItemType Directory -Force -Path $logRoot | Out-Null
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $outLog = Join-Path $logRoot ("gate-{0}.out.log" -f $stamp)
        $errLog = Join-Path $logRoot ("gate-{0}.err.log" -f $stamp)
        $argLine = ($argList | ForEach-Object { Quote-ProcessArg ([string]$_) }) -join ' '

        Write-Host ("[llm-gate] 后台启动：{0} {1}" -f $hostExe, $argLine)
        # 经 cmd 包装并以 ShellExecute（Start-Process 不重定向）拉起：
        # 直接 Start-Process -RedirectStandardOutput 会让子进程继承父 stdout 管道，
        # 调用方 `| Out-String` / `| tail` 捕获时会一直等到 gate 退出（假死）。
        $innerCommand = '"' + $hostExe + '" ' + $argLine + ' > "' + $outLog + '" 2> "' + $errLog + '"'
        $cmdLine = '/d /s /c "' + $innerCommand + '"'
        $proc = Start-Process -FilePath 'cmd.exe' -ArgumentList $cmdLine -WindowStyle Hidden -PassThru
        $deadline = (Get-Date).AddSeconds([Math]::Max(1, $WaitSec))
        while ((Get-Date) -lt $deadline) {
            if ($proc.HasExited) {
                $tail = ''
                if (Test-Path -LiteralPath $errLog) {
                    $tail = (Get-Content -LiteralPath $errLog -Tail 12 -ErrorAction SilentlyContinue | Out-String).Trim()
                }
                throw ("LlmGate 进程提前退出（exit={0}）。err={1} {2}" -f $proc.ExitCode, $errLog, $tail)
            }
            if ((Test-GateListening -Url $listenUrl) -and (Test-GateQuotaReady -Url $listenUrl -TimeoutMs 800)) {
                $listenerPid = $null
                try {
                    $uri = [System.Uri]::new($listenUrl)
                    $listenPort = if ($uri.IsDefaultPort) { if ($uri.Scheme -eq 'https') { 443 } else { 80 } } else { $uri.Port }
                    $listenerPid = (Get-NetTCPConnection -LocalPort $listenPort -State Listen -ErrorAction SilentlyContinue |
                        Select-Object -First 1 -ExpandProperty OwningProcess)
                } catch { }
                $readyPid = if ($listenerPid) { $listenerPid } else { $proc.Id }
                Write-Host ("[llm-gate] 已就绪 pid={0} listen={1} log={2}" -f $readyPid, $listenUrl, $outLog)
                exit 0
            }
            Start-Sleep -Milliseconds 250
        }
        throw ("等待 LlmGate 监听超时（{0}s）：{1}；out={2} err={3}" -f $WaitSec, $listenUrl, $outLog, $errLog)
    }

    if (Test-GateListening -Url $backgroundListenUrl) {
        throw ("端口已有监听：{0}；如需重启请加 -Restart" -f $backgroundListenUrl)
    }
    Write-Host ("[llm-gate] 启动：{0} {1}" -f $hostExe, ($argList -join ' ')) -ForegroundColor Cyan
    & $hostExe @argList
    exit $LASTEXITCODE
}
catch {
    Write-Error ("[llm-gate] 启动失败：{0}" -f $_.Exception.Message)
    exit 2
}
