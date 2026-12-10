# v2rayN TUN DNS Fix — 极简版 (0.2.1)
# 只有一件事: TUN 开着的时候, 加一条 NRPT 规则, 让 "." 的解析走 TUN 的 DNS。
# 没有服务、没有定时任务、没有后台进程, 用完自己跑 -Unfix 删掉。
# 用法(管理员 PowerShell):
#   .\DnsFix-Minimal.ps1           # TUN 开着就加规则, 没开就只打印 WAIT, 什么都不改
#   .\DnsFix-Minimal.ps1 -Status   # 只列出我们自己的规则
#   .\DnsFix-Minimal.ps1 -Unfix    # 只删我们自己的规则
# 注意: 这个脚本不会自动盯着 TUN, TUN 关了规则不会自己消失, 记得手动跑 -Unfix。
# 也没有完整版的诊断(11 秒复现检测)、冲突全量检查和崩溃清理, 要自动化的用 DnsFix.exe。

param(
    [switch]$Unfix,   # 只删我们自己的规则
    [switch]$Status   # 只列出我们自己的规则
)

$ErrorActionPreference = 'Stop'
$OwnerTag = 'Owner=v2rayN-DNS-Fix'   # 认领标记: 删规则只认这一句, 绝不碰别人的规则
$DisplayName = 'v2rayN-DNS-Fix'

# 必须是管理员, 否则加不了 NRPT 规则。
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host '请用管理员身份运行 PowerShell (右键 -> 以管理员身份运行), 再跑这个脚本。'
    exit 2
}

# 只找我们自己的规则(Comment 里带认领标记), 别的规则一律不动。
function Get-OwnRules {
    Get-DnsClientNrptRule -ErrorAction SilentlyContinue |
        Where-Object { $_.Comment -like "*$OwnerTag*" }
}

if ($Status) {
    $own = @(Get-OwnRules)
    if ($own.Count -eq 0) { Write-Host '我们自己的 NRPT 规则: (没有)' }
    foreach ($r in $own) {
        Write-Host ("规则 {0}  Namespace={1}  DNS={2}  备注={3}" -f $r.Name, ($r.Namespace -join ','), ($r.NameServers -join ','), $r.Comment)
    }
    exit 0
}

if ($Unfix) {
    $own = @(Get-OwnRules)
    if ($own.Count -eq 0) { Write-Host '没有我们自己的规则, 不用删。'; exit 0 }
    foreach ($r in $own) {
        # 只按 GUID 删这一条, 绝不用 Get-DnsClientNrptRule | Remove-DnsClientNrptRule (那会删掉所有规则)。
        Remove-DnsClientNrptRule -Name $r.Name -Force
        Write-Host ("已删除我们自己的规则: {0}" -f $r.Name)
    }
    exit 0
}

# ---- 下面是加规则: 先确认 TUN 真的在跑, 否则什么都不做 ----

# 1) v2rayN 和核心进程必须在跑。
if (-not (Get-Process -Name 'v2rayN' -ErrorAction SilentlyContinue)) {
    Write-Host 'WAIT: v2rayN.exe 没在跑, 不加规则。'; exit 0
}
$core = Get-Process -Name 'xray','sing-box' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $core) {
    Write-Host 'WAIT: xray/sing-box 核心没在跑, 不加规则。'; exit 0
}

# 2) TUN 网卡必须 Up 且有 IP (v2rayN 默认的两个名字)。
$tun = Get-NetAdapter -Name 'xray_tun','singbox_tun' -ErrorAction SilentlyContinue |
    Where-Object { $_.Status -eq 'Up' } | Select-Object -First 1
if (-not $tun) {
    Write-Host 'WAIT: TUN 网卡 xray_tun / singbox_tun 没起来, 不加规则。'; exit 0
}
$ip = Get-NetIPAddress -InterfaceAlias $tun.Name -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $ip) {
    Write-Host ("WAIT: TUN 网卡 {0} 没有 IP, 不加规则。" -f $tun.Name); exit 0
}

# 3) DNS 优先用 TUN 网卡上 live 的 DNS, 没有才用 1.1.1.1 (Xray 模板默认值)。
$dns = (Get-DnsClientServerAddress -InterfaceAlias $tun.Name -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Select-Object -ExpandProperty ServerAddresses -ErrorAction SilentlyContinue |
    Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' } | Select-Object -First 1)
if (-not $dns) { $dns = '1.1.1.1' }
Write-Host ("TUN 就绪: {0} ({1}), DNS 用 {2}。" -f $tun.Name, $core.ProcessName, $dns)

# 4) 别人已经占了全局 "." 规则就停手, 不抢、不覆盖。
$foreignGlobal = Get-DnsClientNrptRule -ErrorAction SilentlyContinue |
    Where-Object { $_.Namespace -contains '.' -and $_.Comment -notlike "*$OwnerTag*" }
if ($foreignGlobal) {
    Write-Host 'CONFLICT: 已经有一条别人的全局 "." NRPT 规则, 不加我们的规则, 请先检查那条规则是谁的。'
    exit 1
}

# 5) 我们自己的规则如果已经在了且 DNS 一样, 就不用重复加。
$own = @(Get-OwnRules)
foreach ($r in $own) {
    if (($r.NameServers -join ',') -eq $dns) {
        Write-Host ("已经加过了: 规则 {0} -> {1}, 不用重复加。" -f $r.Name, $dns)
        exit 0
    }
    # DNS 变了: 先删掉我们自己的旧规则, 再加新的 (只动自己的)。
    Remove-DnsClientNrptRule -Name $r.Name -Force
    Write-Host ("DNS 变了, 已删旧规则: {0}" -f $r.Name)
}

# 6) 只加这一条规则。-Namespace "." 就是全部域名; Name 由系统自动分配 GUID。
$created = Add-DnsClientNrptRule -Namespace '.' -NameServers $dns -Comment $OwnerTag -DisplayName $DisplayName -PassThru
Write-Host ("已加 NRPT 规则 {0}: '.' -> {1}。TUN 关掉后请跑 .\DnsFix-Minimal.ps1 -Unfix 删掉它。" -f $created.Name, $dns)
