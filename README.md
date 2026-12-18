# v2rayN TUN DNS 修复 — v2rayN-DNS-Fix

修复 v2rayN TUN 模式下，部分网站打开极慢（约 11 秒）的问题。

这个 DNS 问题的本质不是 v2rayN 的问题，而是 Windows 非要找物理网卡查 DNS，被 TUN 的严格路由模式拦截，超时后才回退。以前我采用的旧方法是用FakeIP ，FakeIP是用虚拟 IP 绕过 DNS 超时；这次的 NRPT 方法是直接修正 DNS 查询路径——不用 FakeIP、不禁用 IPv6、不关严格路由，兼容性更好，更接近根本解决。

**下载（v0.4.8）：[Releases](https://github.com/johnnyliat/v2rayN-DNS-Fix/releases/tag/v0.4.8)**

| 包 | 大小 | 说明 |
|---|---|---|
| `v2rayN-DNS-Fix-0.4.8-alpha.zip`（主包） | 797 KB，一个 `DnsFix.exe`（2.8 MB） | 框架依赖版，需要 .NET 8 Desktop Runtime，正常电脑一般都有 |
| `v2rayN-DNS-Fix-0.4.8-alpha-self-contained.zip`（备用） | 60 MB，一个 `DnsFix.exe`（155 MB） | 自包含版，不用装 .NET 就能跑；个头大，除非没装 .NET 又不想装，否则不用下它 |

SHA-256：

```
v2rayN-DNS-Fix-0.4.8-alpha.zip
7d4cf621c9a6e14ff2a792b58282c235f36759bb308f0ff8d8adbe35b7334911

v2rayN-DNS-Fix-0.4.8-alpha-self-contained.zip
19a36770086877d10a623c578748d3ec110dee567ab0a13d176fe1a580cef344
```

**系统要求：** Windows 10 / 11，64 位。Windows 7 不支持。

## 1. 症状是什么？

开启 TUN 后，部分网站打开很慢很慢，卡十几秒才能打开。解决后正常打开所有网站。

| 解决后 | 解决前 |
|:---:|:---:|
| [![解决后](https://yourimageshare.com/ib/Y5kvc5sfde.gif)](https://yourimageshare.com/ib/Y5kvc5sfde) | [![解决前](https://i.yourimageshare.com/l04ntfqWTf.gif)](https://yourimageshare.com/ib/l04ntfqWTf) |
| **网页打开正常** | **网页卡 10 秒左右** |

## 2. 为什么会这样？

打开网站时，电脑会查 A（IPv4 地址）和 AAAA（IPv6 地址）。在部分 TUN 环境下，Windows 可能把 AAAA 查询发给物理网卡的 DNS，但严格路由和 DNS 防泄漏会拦住这类请求，Windows 就一直重试（约按 1 秒、2 秒、4 秒、4 秒重试），最后拖出十几秒的等待。

我找了一个开启 TUN 后打开很慢的网站 `antigravity.google`，测试结果如下：

| 查询类型 | Windows 默认 DNS | 直接指定 TUN DNS `172.18.0.2` |
|---|---:|---:|
| A + AAAA | **11051 ms** | **4 ms** |
| A（IPv4） | 2 ms | 1 ms |
| AAAA（IPv6） | **11048 ms** | 1 ms |

[![s7u8WLBuVO](https://yourimageshare.com/ib/s7u8WLBuVO.png)](https://yourimageshare.com/ib/s7u8WLBuVO)

**A 查询没问题，卡住的是默认 DNS 路径里的 AAAA 查询。直接指定 TUN DNS 又很快，说明不是 TUN DNS 本身慢。**

想测自己是不是这个问题：

- `172.18.0.2` 换成你自己的 TUN DNS。
- `antigravity.google.` 换成你打开很慢的网站域名，最后的 `.` 留着。

以管理员身份打开 PowerShell，保持 TUN 开启，修改下面的代码并执行：

```powershell
$domain = 'antigravity.google.'
$tunDns = '172.18.0.2'

foreach ($type in 'A_AAAA', 'A', 'AAAA') {
    foreach ($test in @(
        @{ Name = '默认 DNS'; Server = $null },
        @{ Name = 'TUN DNS';  Server = $tunDns }
    )) {
        Clear-DnsClientCache
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $status = '成功'
        try {
            $params = @{ Name = $domain; Type = $type; DnsOnly = $true; ErrorAction = 'Stop' }
            if ($test.Server) { $params.Server = $test.Server }
            $null = Resolve-DnsName @params
        } catch {
            $status = '无记录或查询失败'
        } finally {
            $sw.Stop()
        }
        '{0,-6} {1,-8}: {2,7:N0} ms（{3}）' -f $type, $test.Name, $sw.Elapsed.TotalMilliseconds, $status
    }
}
```

## 3. 怎么解决？

### 方案一：用本程序修复（NRPT，推荐）

手动做这件事，本来要两条命令：TUN 一开，在终端跑 `Add-DnsClientNrptRule -Namespace "." -NameServers "1.1.1.1"`；TUN 一关，再跑命令把规则删掉，否则规则还留着，查询仍走规则里写的 TUN DNS（本程序是 `1.1.1.1`、`8.8.8.8`），只是不再经过 TUN、改走物理网卡直连——这两台是国外 DNS，国内网站可能变慢，但不断网；如果 TUN DNS 本来是国内的，查的还是国内。而且那条整表删除命令 `Get-DnsClientNrptRule | Remove-DnsClientNrptRule -Force` 会删掉**所有** NRPT 规则，不只是自己的，别直接用。

所以写了这个程序：逻辑跟 v2rayN 的 TUN 开关绑定，TUN 一开自动写规则，TUN 一关自动删规则，不用再跑终端。程序用 C# 写，需要 .NET 依赖；整个程序很小，后台占用 20 多 MB，这是这个方案唯一的问题——如果不介意，就是最合适的方案。Go 语言写的话，内存占用可能压到个位数 MB，以后再优化。

程序只写一条 NRPT 规则：命名空间 `.`（全部域名）→ `1.1.1.1`、`8.8.8.8`（TUN 上的 DNS）。规则用系统分配的 GUID 做名字，备注里写着 `Owner=v2rayN-DNS-Fix`；删规则时只删自己的，状态文件丢了也能按备注扫出来删，别的规则一律不动。

**使用步骤：**

1. 解压主包，把里面唯一的 `DnsFix.exe` 放进 v2rayN 文件夹（跟 `v2rayN.exe` 在一起）。
2. 双击 `DnsFix.exe`，点 UAC 的“是”（需要管理员权限，因为要写系统 DNS 规则）。
3. 先点「检测 TUN 是否有问题」：它会实测 `antigravity.google.`，慢的话（A_AAAA 约 11,000 毫秒）就显示“异常”，建议安装。
4. 再点「安装 TUN 补丁」：直接装，几秒就好，安装时不跑检测。
5. 再点「检测 TUN 是否修复好」：A_AAAA 回到 1–2 毫秒，就显示“正常”，修好了。
6. 不想要了：点「卸载 TUN 补丁」，它会停服务、删规则、删服务、删安装文件夹、删状态文件夹，每一步都查过才算数；最后把 v2rayN 文件夹里的 `DnsFix.exe` 自己删掉，就干净了。

窗口里就四个按钮：安装 / 卸载 / 检测有没有问题 / 检测修复好没有。上面三行状态分别是 TUN 开没开、补丁（规则）在不在、检测结果是还没测过 / 异常 / 正常，都是实测的，不是猜的。

[![EMSHn0r5Zi](https://yourimageshare.com/ib/EMSHn0r5Zi.png)](https://yourimageshare.com/ib/EMSHn0r5Zi)

程序界面（v0.4.8，界面和 0.4.7 一样）

**实测结果（2026-12-10，一台 Windows 11 电脑，Xray TUN）：** 0.4.7 时检测 A_AAAA 11,055 毫秒，安装几秒完成，规则写上后复检 A_AAAA 1 毫秒；卸载后 `Get-DnsClientNrptRule` 为空、服务已删，干净。0.4.8 在真机上也测过，完全没问题。0.4.8 改的是 TUN 开关的反应速度：服务本来就不是每 5 秒轮询，而是等 Windows 网卡变化的通知；0.4.7 慢在第一个通知来时程序还没准备好、白等了一下，又跑了一遍完整检测才写规则。0.4.8 改成通知来了先等 500 毫秒、等稳了直接写规则，不跑检测，TUN 一开规则约 1–2 秒就回来了；兜底改成 60 秒悄悄对一次账，没变化什么都不干，平时几乎不占 CPU。

**命令行也可以用**（同一个 exe，在管理员 PowerShell 里）：

```powershell
.\DnsFix.exe detect        # 只读检查，什么都不改
.\DnsFix.exe fix           # 智能模式：复现出慢查询才写规则
.\DnsFix.exe unfix         # 只删自己那条规则
.\DnsFix.exe install       # 装成服务，TUN 开关自动加删规则
.\DnsFix.exe uninstall     # 删服务和规则
.\DnsFix.exe status        # 看规则在不在
```

### 方案二：开启 v2rayN 的 FakeIP（老办法，v2rayN 自带，不用装程序）

FakeIP 就是先返回一个虚拟 IP 给电脑，TUN 再根据这个虚拟 IP 找回原来的域名，按规则去连接真正的网站。这样就绕开了之前卡住的解析过程，网页恢复正常。

1. **安装 v2rayN 最新的测试版本**
   - 截至 2026 年 12 月 8 日，正式版 **7.25.6** 没有“IPv6 FakeIP”选项；**8.0.0 起的测试版**已经有了，所以直接更新最新的测试版就行了。

[![ORtnWPJHNB](https://yourimageshare.com/ib/ORtnWPJHNB.png)](https://yourimageshare.com/ib/ORtnWPJHNB)

2. **打开 v2rayN 的 DNS 进阶设置：**
   - FakeIP：开启
   - IPv6 FakeIP：开启
   - 阻止 AAAA 查询：保持关闭（这个是直接屏蔽 IPv6 地址查询，不是 IPv6 FakeIP）
   - 其余保持原来的设置即可。

[![Image - jEIsqOW9MI](https://yourimageshare.com/ib/jEIsqOW9MI.png)](https://yourimageshare.com/ib/jEIsqOW9MI)

3. **重启 TUN：** 断开 TUN，再重新开启一次更新下。

4. **重新打开浏览器测试：** 看之前首次打开卡十几秒的网站，现在是不是正常了。

**开启 FakeIP 前后对比：**

| ✅ 开启 FakeIP 后 | ❌ 开启 FakeIP 前 |
|:---:|:---:|
| [![8v27yxlE6o](https://yourimageshare.com/ib/8v27yxlE6o.png)](https://yourimageshare.com/ib/8v27yxlE6o) | [![s7u8WLBuVO](https://yourimageshare.com/ib/s7u8WLBuVO.png)](https://yourimageshare.com/ib/s7u8WLBuVO) |
| **网页打开正常** | **网页卡 10 秒左右** |

**但 FakeIP 不是对所有人都管用：** 有用户在 v2rayN 官方 Issue #10439 里反馈，开了 FakeIP + `UseIPv4` 还是慢约 12 秒，没解决；浏览器还会经常弹出来要获取本地扫描设备的权限；Xray 官方作者声明 FakeDNS 有可能会污染本地 DNS，导致 Xray 关闭后“无法访问网络”。FakeIP 能解决就用它，最简单；解决不了、或者受不了上面这些问题，再用方案一的程序。

## 4. 适用范围和已知限制

- 只在 Windows 10 / 11 64 位上做过验证；Windows 7 不支持。
- 实测是在一台 Windows 11 电脑、Xray TUN 上做的；sing-box TUN、以及 Issue #10439 里那种 FakeIP 下 `getaddrinfo` 仍慢的情况，没有验证过，不保证对每种 TUN 都一样有效。先用第 2 节的脚本测一下，确认是 AAAA 慢、TUN DNS 快，再装。
- 已知一个小问题：卸载后 `C:\ProgramData\v2rayN-DNS-Fix` 可能留下一个空文件夹，删掉就行，不影响使用。

## 5. 源码、反馈、许可

- 源码全部开源透明，就在这个仓库里：`src/`（C# / .NET 8，`DnsFix.Core` + `DnsFixGui` 单文件 exe + `DnsFix.Tests`，188 个单元测试）、`BUILD.md`（每次改了什么、怎么验的）、`REPORT-2026-12-10.md`（问题是怎么查出来的）、`SECURITY.md`、`TEST-PLAN.md`。
- 有问题、或者在你电脑上不管用，请到 [Issues](https://github.com/johnnyliat/v2rayN-DNS-Fix/issues) 反馈，附上窗口日志和 `Get-DnsClientNrptRule` 的结果。
- 本项目与 v2rayN、Xray 官方无关，没有向它们提交过任何修改。
- 许可：MIT，见 [LICENSE](LICENSE)。

本项目链接认可 [LINUX DO](https://linux.do)、[NodeSeek](https://www.nodeseek.com/)、[NodeLoc](https://www.nodeloc.com/)、[SB](https://sb.sb/) 社区，并在社区分享与交流。

相关项目：[VPS搭子](https://github.com/johnnyliat/vpsdazi) · [v2rayN 增强规则 · 国内外分流](https://github.com/johnnyliat/v2ray-rules-dat-enhanced) · [Shadowrocket 懒人配置 · DNS 分流](https://github.com/johnnyliat/shadowrocket-lazy-dns-split)
