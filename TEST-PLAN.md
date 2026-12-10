# Windows test plan (not executed)

Run in a VM with a snapshot first, then on li's real PC. Before starting,
save the initial NRPT state for comparison only (never auto-import it):

```powershell
Get-DnsClientNrptRule | Select-Object Name,Namespace,NameServers,DisplayName,Comment | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 .\nrpt-before.json
Get-DnsClientNrptPolicy -Effective | Format-List
Get-NetAdapter | Format-Table Name,InterfaceDescription,Status,ifIndex
```

| # | Scenario | Pass condition |
|---|---|---|
| 01 | `dotnet build` + `dotnet publish -r win-x64 --self-contained` on Windows | No errors; EXE runs; `dotnet test` 32/32 pass on Windows |
| 02 | `detect` with TUN off | WAIT, no NRPT section changes, exit 0 |
| 03 | `detect` with Xray TUN on | READY, correct adapter/DNS/core, timings shown |
| 04 | `detect` with sing-box TUN on | READY, DNS 172.18.0.2 (and fdfe:dcba:9876::2 if present) |
| 05 | `detect` with main + pre-service cores | READY, picks the TUN core, does not say AMBIGUOUS |
| 06 | `fix --dry-run` | Prints the exact rule it would create, changes nothing, NRPT snapshot identical |
| 07 | `fix` with slow A_AAAA reproduced | Rule created, GUID recorded in state.json, effective policy shows it |
| 08 | `fix` with no slow lookup (Smart) | Refuses, explains why, no rule created |
| 09 | `fix --force` with no slow lookup | Creates the rule (AlwaysSync behaviour) |
| 10 | After `fix`: A/AAAA/A_AAAA, 2 domains, cold + warm | Timeout rate 0, P95 back under ~300 ms |
| 11 | `unfix` | Only our rule removed; foreign rules untouched; NRPT snapshot == before |
| 12 | Fast TUN on/off × 30 | No duplicate rules, no leftover own rule; record P50/P95 cleanup time |
| 13 | Switch node / switch core | Old rule removed, new rule created with new DNS if it changed |
| 14 | Kill core / kill GUI, leftover adapter | No rule kept pointing at a dead DNS entry |
| 15 | Kill service, restart (SCM recovery) | Service restarts, stale own rule cleaned up |
| 16 | Network switch / sleep-wake | Route change triggers re-check; rule not blindly kept |
| 17 | Foreign global `.` rule already present | `fix` refuses, foreign rule untouched |
| 18 | Domain-joined / GPO NRPT present | `fix` refuses |
| 19 | Same DisplayName, foreign rule | Not deleted by `unfix` or `emergency-recover` |
| 20 | Same marker, different Namespace | Refused, rule retained, no guessing |
| 21 | New foreign rule appears while ours is active | Ours is removed, foreign rule stays |
| 22 | `Add` times out / is interrupted | Cleanup attempted immediately, then re-checked; no unconfirmed success reported |
| 23 | DNS candidate unresponsive or route changed | Rollback, other DNS settings untouched |
| 24 | Multiple v2rayN installs / other VPN / unknown core | No automatic modification (WAIT/AMBIGUOUS) |
| 25 | Config damaged, relative path, spaces/Chinese path | Safe identification or no modification; no injection |
| 26 | Reparse point / non-local disk | Scan/install refused |
| 27 | DNS effect: A/B/A (no patch / patch / rollback), same network + node, several domains | Record A, AAAA, A_AAAA, P50, P95, timeout rate, cold + warm; also test a program using system `getaddrinfo`, not only PowerShell |
| 28 | `install` / service / DACL | Service runs only from Program Files; a normal user cannot modify the EXE/owner/root files |
| 29 | `uninstall` | Service disabled/stopped/deleted, own rule cleaned, foreign rules unchanged, files+logs kept |
| 30 | `emergency-recover` (preview, then `--apply`) | Preview writes nothing; `--apply` disables/stops service first, removes only owned rules, refuses on path mismatch or missing owner |

## Release gate

No public release until 01–30 applicable items are executed and recorded
with date, Windows build, v2rayN version, core, and pass/fail/un-tested.
Performance targets are set from measured results, not from the alpha's
targets. The alpha's C++ + PowerShell-mock checks do not count as Windows
verification of this C# build.
