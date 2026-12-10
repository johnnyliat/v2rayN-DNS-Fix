## 0.4.8 — TUN back on takes 5–10 s for the rule to reappear; make it event-driven (2026-12-10)

li, after 0.4.7 was verified on his machine: "再次开启 tun，差不多过了
5–10 秒自动开启了，这个速度正常吗，为什么慢呢" — then: "能不能不靠秒检查，
靠什么服务改变自动触发呢，会不会更节省性能呢，能实现吗". Yes. This version
answers it.

### What I investigated first — the premise was wrong

The worker NEVER polled every 5 s. Reading `Worker.cs` (0.4.7) showed it
already waited on the native interface-change notification:
`IWindowsSystem.SubscribeInterfaceChange` → iphlpapi
`NotifyIpInterfaceChange(AF_UNSPEC)` — the same notification .NET's
`NetworkChange.NetworkAddressChanged` is delivered from on Windows —
with 5 s only as the fallback timeout in `wake.Wait(5 s)`. Swapping in
the managed `NetworkChange` event would have changed nothing
observable: same notification source, one more threadpool hop, and a
regression risk on the binary li had just verified (its TUN-off
auto-remove already proved the event path works on his machine). So
0.4.8 keeps the native subscription and fixes the two things that
actually caused the 5–10 s:

1. **The first event fires too early.** One TUN toggle fires several
   notifications while the core is still starting, so the first wake's
   Scan is not READY yet and that wake is wasted — the apply then
   waited for the next wake (the 5 s fallback).
2. **That wake re-diagnosed.** The worker reconciled through
   `FixAsync(force:false)`, whose Smart mode re-ran a FULL diagnosis
   (~1 min of 11 s samples when the stall reproduces — the codebase's
   own figure) before writing anything. The diagnosis already happened
   before install (GUI button 3 / CLI `fix`); re-proving it on every
   toggle is pure waste.

### Fix

- **500 ms settle after an event** (`ServiceWorkerLoop.SettleDelay`):
  wait for the burst to settle so Scan sees the finished state on the
  first reconcile. Deliberately NOT a drop-window filter: dropping
  every event inside N ms of the last one would swallow a genuine rapid
  toggle (TUN off then back on inside the window), and the ON would
  then wait for the 60 s fallback. The settle + idempotent reconcile
  cannot lose a toggle.
- **Direct maintenance reconcile** (new `ServiceReconciler` in Core):
  TUN READY + rule absent → `ApplyDirectAsync` (Scan gate,
  conflict/policy checks, create, post-create verification — no
  diagnosis, no probe, seconds). TUN not READY → `RecoverStaleRule`
  (remove our rule if present, silent no-op otherwise). No-op outcomes
  (`AlreadyApplied` / `NoRuleToRemove`) write nothing, delete nothing,
  log nothing — an unrelated network event (Wi-Fi switch) costs one
  Scan + one NRPT listing and zero mutations. Smart diagnosis stays
  where it belongs: CLI `fix` (force:false, unchanged) and the two GUI
  detection buttons (unchanged). The 0.4.7 test
  `Worker_StillCallsFixAsyncForceFalse` was updated to assert the new
  path, with this reasoning in its comment.
- **Fallback is now 60 s** (`ServiceWorkerLoop.FallbackInterval`),
  silent when nothing changed: it exists only to heal a missed event,
  sleep/wake, or a service start while TUN is already on. Idle CPU is
  ~0: one Scan + one NRPT listing per minute, no network, no writes,
  no log lines when steady. The change-only log guard (0.3.0) is kept.
- **The loop moved to Core** (`ServiceWorkerLoop`): Worker.cs is now a
  thin BackgroundService shell (`await Task.Yield()` stays there — it
  is the StartAsync call that runs synchronously). The test project
  references Core only, so a loop living in the GUI project could only
  ever be asserted by source-reading, never executed; now the
  event-driven loop is DRIVEN in tests (burst → one write, unrelated
  event → no action, TUN on/off through the loop).

### Verification — 188 tests green, 0 warnings

- `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- Reflection runner (`/tmp/testrunner`, `dotnet test` still does not
  work in this VM — testhost never connects, as in every version):
  **188 passed, 0 failed** (174 at 0.4.7 + 14 new).
- New tests (`V048Tests`): `Reconciler_EventTunOn_WritesRule` /
  `Reconciler_EventTunOff_RemovesRule` (event-driven state change
  writes/removes the rule); `Worker_BurstInterfaceEvents_WriteRuleExactlyOnce`
  (5 rapid interface events → exactly ONE rule write, driven through
  the real loop); `Reconciler_RepeatedCallsWhileApplied_WriteNothing`;
  `Reconciler_UnrelatedChange_NoActionNoWrite` +
  `Worker_UnrelatedEventWhileSteady_NoAction` (unrelated event: no
  write, no delete, no log spam); `Reconciler_Fallback_MissingRule_Reapplies`
  / `Reconciler_Fallback_StaleRule_Removes` (the 60 s fallback heals a
  missing/stale rule — event and fallback share the one reconcile);
  `Reconciler_AlreadyPresent_NoRecreate`;
  `Worker_Waits60sFallback_Not5s` / `Worker_Settles500msAfterEvent` /
  `Worker_StillSubscribesToInterfaceChangeEvents` /
  `Worker_ReconcileIsChangeOnly_NoLogSpamOnSteadyState` (source guards).
- Fake fixed too: `FakeWindowsSystem` gained a `CreateCalls` counter
  and a triggerable interface-change subscription
  (`SimulateInterfaceEvents` + `TriggerInterfaceChange`, default off so
  every existing test still sees the old null).
- Debugging note, kept because it will bite again: the first full runs
  "hung" at 177/188 with no output — the cause was the test harness,
  not the product. `/tmp/testrunner` references the test project, so
  its bin folder held a STALE copy of `DnsFix.Tests.dll` (06:39, before
  the burst-test fix); `Assembly.LoadFrom` returned the already-loaded
  stale copy, and the stale burst test deadlocked exactly as designed
  (it called the blocking loop on the test thread). Proven by
  `/proc/<pid>/maps` showing the runner's own bin copy. Fix: rebuild
  the runner (`dotnet build /tmp/testrunner/testrunner.csproj`) before
  trusting it — after that, 188/188 in 8 s. Also found while debugging:
  calling the loop's `RunAsync` directly on the test thread deadlocks
  (it blocks in `wake.Wait` before any trigger can run); tests must
  start it via `Task.Run`. Production is safe: `Worker.ExecuteAsync`
  yields first, so the loop runs on a threadpool thread there.
- Binary check on the framework-dependent exe: MZ, PE32+ x64,
  `requireAdministrator` in the manifest, title
  "v2rayN TUN DNS 修复 0.4.8", old title "v2rayN TUN DNS 修复 0.4.7"
  absent.

### Packages

- Main: `v2rayN-DNS-Fix-0.4.8-alpha.zip` (797 KB), SHA-256
  `7d4cf621c9a6e14ff2a792b58282c235f36759bb308f0ff8d8adbe35b7334911`
  — one file only (`DnsFix.exe`, 2,806,466 B, framework-dependent).
- Backup: `v2rayN-DNS-Fix-0.4.8-alpha-self-contained.zip` (60 MB),
  SHA-256 `19a36770086877d10a623c578748d3ec110dee567ab0a13d176fe1a580cef344`
  — one file only (`DnsFix.exe`, 155,339,098 B, self-contained).
- 0.4.0–0.4.7 zips untouched.

### Honest gaps — needs li's Windows PC

The rendered window itself, and the one number this version exists
for: TUN back on → the rule should appear in ~1–2 s now (500 ms
settle + a direct write), not 5–10 s. If it still takes 5–10 s, the
event is not arriving promptly on his machine (or the first Scan is
still not READY) and the 60 s fallback is doing the work — the
diagnostic.log timestamps will show which. Also still unproven:
service auto-remove on his machine after the loop move (same code
path, but the loop is new), GitHub click, CLI mode. The
self-contained zip still omits the 5 WPF native DLLs from the publish
folder (same known gap as 0.4.6 — if the self-contained exe ever fails
to start, those DLLs are the first suspect).

## 0.4.7 — Install is slow (re-diagnoses) + 补丁状态 lies + rule NOT cleared on TUN-off + uninstall leaves the rule + "不要瞎显示" (2026-12-10)

Seven stacked briefs from li, all in one version — they turned out to be
one root cause, not seven bugs.

1. Install is slow: his 0.4.6 log shows Install re-running a FULL Smart
   diagnosis (Probe 1.1.1.1/8.8.8.8, antigravity A_AAAA 11,036/11,037 ms,
   Diagnosis lines, ~1 min) AFTER the service was already registered and
   started, before "Applied NRPT rule {3B88A720-...}". He asked why
   installing runs a detection once.
2. 补丁状态 lies: he turned TUN OFF, "v2rayN TUN 补丁状态" still showed
   开启. It showed whether the SERVICE is installed/running, not whether
   the NRPT RULE is present. The service stays running while TUN is off.
3. URGENT, real bug: he ran `Get-DnsClientNrptRule` THREE times after
   TUN off — the SAME rule {3B88A720-061A-455A-A98F-B69F55180C2E} was
   still there every time. The v0.2.3 service auto-removed on TUN-off
   (verified 11:36), but 0.4.6 does not.
4. Uninstall screenshot PROVES it: "正在删除自己的 NRPT 规则：没有记录
   到自己的规则，不用删。" — then "已卸载：服务停了，自己的规则删了，
   服务删了。安装文件夹也删了。" printed TWICE (second time false),
   then the garbled "TUN 补丁：开启 → 关闭服务已停（装了，但现在没在
   跑）。" — while the rule was still live in PowerShell.
5. li's hard rule, his own words: "安装卸载实际状态都要有检测不要瞎
   显示，不准确的显示误导人" — install/uninstall actual status must be
   DETECTED, do not display blindly.
6. GUI Uninstall must clean like the manual steps — including the
   ProgramData state/log folder — with verification after each step.
7. And the question underneath it all: v0.2.3 was fully verified on his
   real machine — why are there problems again now?

### Root cause — found by reading the code, not guessed

The 0.2.3 verified path was ONE path, end to end: CLI install copied the
publish folder, the SERVICE worker wrote the rule and recorded its GUID
in the shared state file, the worker removed it on TUN-off, Uninstall
read that state and deleted it. The GUI versions (0.3.0–0.4.6) added NEW
paths that BYPASSED it: GUI Install called `FixAsync` (diagnosis + write
rule directly), so the rule was written by the GUI; the GUI status was
set optimistically from the service; the GUI log was batched; the
single-file merge changed the copy logic. Each new GUI layer added a new
untested path instead of reusing the verified one.

The orphaned rule has a code-proven mechanism, and li's uninstall log
pins it down:

- `Engine.CleanupOwnRule` (old) deleted a rule ONLY if the GUID was in
  its own state file, and — the killer line — when the listing did NOT
  show the rule (`own is null`) it called `SaveStateAfterRemoval`, which
  ERASED the recorded GUID while the rule still existed in the system.
  That is the only code that clears the record (verified by grep:
  `SaveStateAfterRemoval` is called only from `CleanupOwnRule`).
- The uninstall log says "没有记录到自己的规则" — so the record was
  ALREADY gone before uninstall ran. The only way that happens is a
  `CleanupOwnRule` run whose listing missed the live rule: the worker's
  TUN-off cleanup (`RecoverStaleRule`) or a `FixAsync` failure path.
- The listing on li's machine is the read-only registry fallback
  (`ListNrptRulesFromRegistry`) — CIM `PS_DnsClientNrptRule.Get` fails
  in-process on every detect while CIM Add works. A listing that misses
  the rule is the one failure the old code could not survive: it treated
  "not in the listing" as "rule is gone" and erased the only pointer to
  it. After that, the worker's guard (`state.OwnRuleGuid is null` →
  return true without scanning) and Uninstall's state-only lookup were
  both blind to the rule forever.
- The registry parser itself was checked (`NrptParsing.ParseRegistryRule`
  handles string and string[] Name values; `ParseGenericDnsServers`
  handles REG_SZ) — no systematic skip bug was found there. The exact
  moment the listing missed the rule on li's machine cannot be proven
  from here (no access to his state.json / diagnostic.log); what is
  proven is the erase path and that the uninstall log matches it
  exactly. The fix removes the dependency, so the precise trigger no
  longer matters for correctness.

### Fundamental fix — restore the 0.2.3 path, make deletion scan-based

- **Install is fast, no diagnosis** (`Engine.ApplyDirectAsync` =
  `FixAsync(force:true, skipProbe:true)`): GUI "安装 TUN 补丁" goes
  straight to find exe → find v2rayN → copy to Program Files → register
  + start service → write the rule directly → verify in effective
  policy → "已安装，规则已生效". No antigravity, no Probe, no Diagnosis
  lines. What still runs: Scan READY gate, NRPT listing + conflict /
  policy checks, already-applied early return, create, post-create
  verification. The rule IS recorded in the shared state file by
  `FixAsync.SaveState` — the same `%ProgramData%\v2rayN-DNS-Fix\state.json`
  the service and uninstall read (pinned by
  `ApplyDirect_WritesRule_NoDiagnosis_NoProbe_Live`: state GUID == rule
  GUID). Diagnosis lives ONLY in the two detection buttons and in CLI
  `fix` (Smart gate, unchanged). Service worker unchanged
  (`FixAsync(force:false)`).
- **Patch status = rule present** (`GuiPresenter.Lines(snap)` no longer
  takes a service status): "v2rayN TUN 补丁状态：开启" = our NRPT rule
  is present right now; "关闭" = no own rule present. TUN-off →
  service auto-removes → light refresh flips to 关闭 and logs the exact
  line "TUN 已关闭，规则已自动删除。" TUN-on → service re-applies →
  flips to 开启, "TUN 已开启，规则已自动写好。" The old duplicate
  own-rule log block ("规则已生效。/规则已不在。") is gone — it
  duplicated the flip line now that ServiceValue IS rule presence.
- **Deletion scans the live NRPT list** (`NrptOwnership.FindOwnedRules`,
  new): Uninstall and the service worker find OUR rules by Comment
  marker (`Owner=v2rayN-DNS-Fix` + InstallId) in the live list and delete
  exactly those GUIDs, even with an empty/lost state file. DisplayName
  is NEVER used as identity (a foreign rule could share the friendly
  label) — same rule as `IsOwnRule`, minus the GUID. Each delete
  re-reads by GUID immediately before removal
  (`DeleteOwnRuleByGuid`); a rule whose ownership changed is refused.
- **Never erase the record on a missed listing** (rewritten
  `CleanupOwnRule` → `(bool Ok, int Removed)`): order is (1) recorded
  GUID in the listing, (2) direct Get-by-GUID (a different read path
  from list-all — it can see a rule the listing missed), (3) marker
  scan. The record is cleared ONLY after a rule was actually deleted,
  or when two reads agree it is gone (listing misses it AND a real CIM
  Get-by-Name — not the list fallback — returns null). Otherwise the
  record is KEPT and a warning is logged (deduped per Engine instance,
  so the worker's 5 s loop does not spam diagnostic.log). A missed
  listing is a possibly-blind listing, not proof the rule is gone.
- **Worker heals orphans** (`RecoverStaleRule`): the old guard skipped
  the scan entirely when the state had no GUID — that is how the
  orphan survived. The scan now runs whenever the install exists
  (owner.txt present) and TUN is off, regardless of state. Cost: one
  local NRPT listing per 5 s loop iteration while TUN is off (no
  network, no CIM writes). When nothing is found and nothing is
  recorded the call is silent, so a steady TUN-off state does not
  churn the log.
- **No optimistic UI anywhere** (li's hard rule): every status change
  is do the work → re-read the real state → display what the re-read
  shows. `MainForm.RefreshAsync` derives both lines from a fresh
  `DetectAsync` + live `ServiceStatus()`; `_serviceInstalled` is set
  ONLY there, never from Install's return (the optimistic assignment
  is deleted). After Install, the form re-reads live (fresh detect +
  service status) and prints "已修复" ONLY if service is Running AND
  the rule is present — otherwise it logs the real failure
  ("服务没在跑" / "复查没找到规则") and claims nothing. After
  Uninstall, the status comes from the same live refresh.
  Reconciliation of brief 2 vs brief 4, stated plainly: the STATUS
  LINE means rule present (brief 2 — that is what li thinks it means
  and what the screenshot confirmed); the INSTALL SUCCESS CLAIM
  requires BOTH service Running AND rule present (brief 4). If the
  rule is present but the service stopped, the line honestly shows
  开启 and the log says the service is not running.
- **Summary printed once, and only true** (`GuiServiceControl`):
  Install/StartService no longer log their final summary through
  `log` (that printed "服务已装好并启动：…" twice in li's 0.4.6 log);
  the summary is RETURNED and MainForm appends it once. Uninstall's
  summary is built from verified facts only.
- **Garbled line fixed** (`GuiPresenter.PatchFlipLogLine`): the flip
  line is built with proper punctuation — 0.4.6 printed
  "TUN 补丁：开启 → 关闭服务已停（装了，但现在没在跑）。" (missing
  "，" and "。" between 关闭 and 服务已停); the fixed line reads
  "TUN 补丁：开启 → 关闭，规则已不在。服务已停（装了，但现在没在
  跑）。" Every other status-change line was audited — the TUN line
  ("TUN：关闭 → 开启。") already had its "。".
- **GUI Uninstall cleans like the manual steps**
  (`GuiServiceControl.UninstallAsync`, rewritten): 1. stop service,
  verify stopped (a service that will not stop aborts everything —
  it would re-apply the rule within seconds); 2. delete OUR rules by
  live scan, log each GUID, then RE-SCAN and verify none remain — if a
  rule is still there, abort before deleting the service and log
  "规则还在，没删掉：{GUID}" + the manual PowerShell step
  (`Remove-DnsClientNrptRule -Name "{GUID}" -Force`); if the record
  was kept (blind listing, absence unconfirmed), abort too; 3. delete
  service, verify `Get-Service` no longer finds it; 4. delete install
  folder `C:\Program Files\v2rayN-DNS-Fix`, verify gone; 5. delete
  state/log folder `C:\ProgramData\v2rayN-DNS-Fix` (state + logs —
  the manual clean deletes it; a fresh test starts with no leftover
  state and a new InstallId on the next install), verify gone; 6. only
  then print ONCE: "已卸载干净：服务已删，规则已删，安装文件夹已删，
  状态已清。" (adaptive clauses when something was already absent:
  "服务本来就没装" / "规则本来就没有" / "安装文件夹本来就没有" /
  "状态本来就干净"; when there was no install record at all the rule
  cannot be verified by marker scan, so the prefix says "已卸载，但规
  则没法确认：" instead of claiming "干净".) The GUI exe itself in
  the v2rayN folder cannot delete itself while running — li deletes
  the single DnsFix.exe himself afterwards; that is the only manual
  step left (see DELIVERY). The CLI `uninstall` is UNCHANGED (keeps
  ProgramData for inspection, as 0.2.1 decided) — the GUI path is the
  one li asked to clean fully. `StateStore.WriteAtomic`/`AppendLog`
  now recreate the data dir on write, so a reinstall in the same GUI
  window (after ProgramData was deleted) works instead of failing
  with DirectoryNotFoundException.
- **UnfixAsync contract** is now `(bool Ok, int Removed, string
  Message)`: Ok=false only on refusal/failure; Ok=true with Removed=0
  means nothing found (including "no install record at all", which is
  "nothing to do", not a failure). Callers that must not orphan a rule
  (CLI/GUI uninstall) check `ReadState()?.OwnRuleGuid` after it and
  abort service deletion while the record is kept.

### Verification — 174 tests green, 0 warnings

- `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- Reflection runner (`/tmp/testrunner`, `dotnet test` still does not
  work in this VM — testhost never connects, as in every version):
  **174 passed, 0 failed** (153 at 0.4.6 + 1 split presenter test +
  6 install-fast + 14 scan/delete/status/uninstall).
- New tests, by brief: `PatchFlipLogLine_*` (exact TUN-off/on lines,
  punctuation, no "关闭服务" garble); `FindOwnedRules_MarkerOnly_
  DisplayNameNeverIdentity`; `Unfix_ScanFindsRuleWithEmptyState_
  DeletesIt` (li's exact case: rule {3B88...} live, state empty →
  deleted by scan, GUID logged); `Unfix_ListingBlind_GetByGuidStill
  Deletes` (blind listing, Get-by-GUID works → deleted);
  `Unfix_FullyBlindListing_KeepsRecord_AndWarns` (both reads blind →
  record KEPT, warning logged, rule untouched);
  `RecoverStaleRule_TunOff_RemovesRuleByScan_EmptyState` (worker path);
  `V023Regression_GuiInstall_TunOn_RulePresent_TunOff_RuleGone_
  UninstallClean` (the full 0.2.3 flow, same Engine/ServiceInstaller/
  Uninstall code the CLI uses); `GuiUninstall_RulePresent_EmptyState_
  CleansEverything_SummaryOnce` (brief 6: rule gone, service gone,
  both folders gone, exact summary once);
  `GuiUninstall_DeleteFails_AbortsBeforeServiceDelete_NoFalseClaim`
  (delete throws → abort, service kept, no false claim, status still
  开启); `Install_RuleWriteFails_StatusStaysOff`;
  `MainForm_InstallVerifiesBothLive_NoOptimisticFlag`;
  `RefreshAsync_ReadsLiveState_NotCachedFlag`.
- Updated tests: `GuiPresenterTests` (Lines now takes only the
  snapshot; service-Running + no rule → 关闭; rule present → 开启),
  `V044Tests.StatusValues_AreOnlyOnOrOff_ForBothStateLines` (rule x
  TUN matrix), `LogicTests.Unfix_WithNoRecordedRule` (no record =
  Ok=true), `CommandResilienceTests.Unfix_WithListNrptRulesFailure`
  (still false, no throw), `V041Tests` LiveLog tests (ambiguous
  refusal line is Chinese now, behaviour unchanged),
  `V046Tests` uninstall live-log tests (finally blocks guard the
  ProgramData dir the new uninstall deletes itself).
- Fake fixed too: `FakeWindowsSystem.StopService`/`StartService`
  were no-ops (a fake that does not stop cannot prove an uninstall
  that verifies "service actually stopped") — they now change
  `ServiceRunning`; `ProgramFilesDir` is settable for the folder
  test; `ThrowOnCreateNrptRule` / `FailDeleteOwnRule` inject the two
  failure modes.
- Binary check on the framework-dependent exe: MZ, PE32+ GUI,
  `requireAdministrator` in the manifest, title
  "v2rayN TUN DNS 修复 0.4.7", all three labels + "还没测过" +
  "点击下方按钮开始" + both exact flip lines + "规则还在，没删掉"
  present (UTF-16LE); "v2rayN TUN DNS 修复 0.4.6" / "已刷新" /
  "没有记录到自己的规则" / "关闭服务已停" absent. (The full
  "已卸载干净：…" sentence is built dynamically from parts, so it
  is not one literal in the binary — the runtime test asserts it
  exactly instead.)

### Packages

- Main: `v2rayN-DNS-Fix-0.4.7-alpha.zip` (795 KB), SHA-256
  `3d7b6476fb23022b663434daf3eb7b0910798a531d6307a71fdff8775bd385df`
  — one file only (`DnsFix.exe`, 2,802,370 B, framework-dependent).
- Backup: `v2rayN-DNS-Fix-0.4.7-alpha-self-contained.zip` (60 MB),
  SHA-256 `ff0a91c4abec6b0b6e97e7d60e27b21a6f392c5c5f967c4da07fa7554a2adbcb`
  — one file only (`DnsFix.exe`, 155,335,002 B, self-contained).
- 0.4.0–0.4.6 zips untouched.

### Honest gaps — needs li's Windows PC

The rendered window itself, the GUI install/uninstall/status flips on
his real machine (TUN off → 补丁状态 flips to 关闭 + the auto-delete
log line; uninstall → the exact "已卸载干净" summary once), the
service auto-remove on his machine (the blind-listing question can
only be settled there — if the listing is blind AND the record is
already lost (0.4.6's damage), the tool cannot see the rule at all;
the manual step is `Get-DnsClientNrptRule` in PowerShell, which uses
the working cmdlet, then `Remove-DnsClientNrptRule -Name "{GUID}"
-Force`), GitHub click, CLI mode. The self-contained zip still omits
the 5 WPF native DLLs from the publish folder (same known gap as
0.4.6 — if the self-contained exe ever fails to start, those DLLs are
the first suspect). The layout geometry and the install/uninstall/
status code paths are proven by execution; the rendered result and
the real-machine listing behaviour are the remaining proof, and li's
screenshot + PowerShell checks are what count. I do not claim
"checked, no problem" for the rendered window or for his machine's
listing.

---

## 0.4.6 — third line was MISSING + install/uninstall now stream live + the log is really live (2026-12-10)

li tested 0.4.5 himself and found the third line missing: the status
box showed only two lines, no "v2rayN TUN 检测结果：还没测过" anywhere.
He asked: "第三个呢？你是不是把文字拉高了框框 没把框框显示拉高啊"
— did you make the TEXT taller but not the BOX? He is right.

### Root cause — the box was never actually made taller

In 0.4.4/0.4.5 the rows were raised to 36 px and the MODEL said the box
was 140 px, but the ACTUAL form put the status box in an AutoSize root
row, and the box is a plain Panel. A Panel's PreferredSize does NOT
reflect a Dock=Fill child — docked controls are excluded from the
preferred-size calculation — so the AutoSize row gave the panel a height
too small for three 36 px rows, and the inner table clipped the third
row below the panel's bottom edge. The text was made taller; the box
that shows it was never actually made taller. Model number (140) and
form number diverged, and nothing on this Linux VM could see it — the
same blind-build problem as before (see §0.4.3 honest limit).

### Fundamental fix — height comes from content, in one place

- The status row is now Absolute `WindowLayout.StatusBoxHeight`
  (148), not AutoSize. The panel's Height is set explicitly to
  `StatusLayout.StatusBoxInnerHeight` (142) with the same number as
  its MinimumSize, and the inner table's Height is explicit
  (3 x 36 = 108). All three numbers come from the same constants
  the model uses — `StatusLayout` is the single source of truth.
- `MainForm.EnsureStatusBoxFits()` re-checks the REAL laid-out heights
  at Load time and again when first shown (after DPI scaling) and
  grows the row + panel by any shortfall, so the third row can never
  be clipped again. If the heights are already right it does nothing.
- Tests execute this: `StatusBoxHeight_IsContentDerived_ThreeRowsFit`
  (142 = 3x36 + 32 + 2, 148 = 142 + 6; one pixel short fails),
  `StatusRow_IsAbsolute_NotAutoSize_InMainForm`,
  `StatusBoxAndTable_HaveExplicitHeights_InMainForm`,
  `EnsureStatusBoxFits_GuardExists_AndIsCalledOnLoadAndShown`,
  `ThirdRow_FullyInsideStatusBox_ByLayoutGeometry` (third row ends
  exactly at the panel client area's bottom edge).

### Box a bit bigger than the text (li, 0.4.6)

li added: the box height must follow the content — three lines how
high, the box how high — and the box should be a bit bigger than the
text, not an exact fit, so no text ever touches the border. Padding
went 12 -> 16 px top and bottom (+8 px total): the box is 142 px
(3x36 rows + 16+16 padding + 2 border), root row 148 px. Clear space
above the first line (16 px) and below the third line (16 px) — tested
by the extra-margin assertions in `ThirdRow_FullyInsideStatusBox`.

### Install / uninstall now stream live, step by step (li, 0.4.6)

li tested the exe NOT placed in the v2rayN folder and found detection
scrolled detailed code while install/uninstall showed only 2 summary
lines ("正在卸载…" / "已卸载：…"). He asked for the same code
scrolling on install/uninstall.

- Every step is now logged the moment it happens, with real values:
  install — finding DnsFix.exe (path + bytes) → finding v2rayN
  (running process / folder) → copying the single exe to Program
  Files (source → destination, bytes) → registering + starting
  service V2rayNDnsFix (sc.exe create + start, InstallId) → verify.
  Uninstall — stopping the service → deleting ONLY our NRPT rule
  by its GUID → deleting the service → deleting the Program Files
  folder. A step that fails logs its real error and stops.
- The steps go through `Engine.EmitLog` — the SAME LiveLog event
  detection uses (diagnostic.log + Console + LiveLog) — so the GUI
  shows them live, and the returned summary is the LAST line, never
  the only one. No separate summary-only path. `FixAsync`'s
  diagnosis samples also stream now (see below).
- Tests: `Install_LogsAtLeastThreeDistinctLines_Live`,
  `Uninstall_LogsAtLeastThreeDistinctLines_Live` (each fires >= 3
  distinct LiveLog lines), `LiveLog_DeliveredDuringUninstall_
  NotOnlyAfter` (see below).

### Is the log live, or only shown after the terminal finishes? (li asked)

li: "不能实时同步是吗 只能终端跑完再显示过来是吗" — he was right
to ask, because it WAS batched for detection: `OnDiagnoseAsync`
ran the whole ~1 min diagnosis on a background thread and only then
looped over `result.Samples` appending lines — the window showed
nothing for a minute, then all the lines at once.

- 0.4.6 fix: `SystemDiagnosis.DiagnoseAsync` takes an `onSample`
  callback, invoked synchronously the moment each sample finishes.
  The GUI passes a callback that appends the sample line immediately
  (marshalled to the UI thread); `Engine.FixAsync` passes one that
  logs through `Engine.Log` (same LiveLog event), so the CLI/service
  stream samples live too. The P50/P95 + verdict + summary lines
  still come at the end — they need all samples, that is not
  batching, it is arithmetic.
- Why install/uninstall LOOK faster than detection: they take seconds,
  so their lines appear almost all at once — that is speed, not
  batching. Detection takes ~1 min because each A_AAAA sample can
  take ~11 s, so its lines appear one by one over that minute. No
  artificial delays were added to fake streaming.
- Proof, not assertion: `LiveLog_DeliveredDuringUninstall_
  NotOnlyAfter` blocks the LiveLog subscriber on the "正在删除服务"
  line and proves the uninstall task is still running and the
  service still installed at delivery time; `DiagnoseAsync_
  StreamsEachSampleLive_BeforeItReturns` does the same for the
  first diagnosis sample. Both fail if lines are collected and
  shown only at the end.

### Everything else unchanged from 0.4.5

Lines 1–2 renamed ("v2rayN TUN 开关状态" / "v2rayN TUN 补丁状态",
values only 开启/关闭), third line only 还没测过 / 异常 / 正常
(A_AAAA P95 >= 3,000 ms = 异常, < 3,000 ms = 正常, timeout = 异常;
numbers scroll in the log), three-column alignment (name / colon /
value), window 780x740 with 16 px bottom padding, single exe, no
scripts folder, no "暂停 + 紧急恢复" link, no "已刷新。" line, no
GitHub icon (pure text only), bottom note wraps fully, buttons 2x2,
live transcript with "点击下方按钮开始" placeholder.

### Verification (Linux, 2026-12-10)

- Clean rebuild `dotnet build -c Release --no-incremental`:
  **0 warnings, 0 errors**.
- **153/153 unit tests pass** via the reflection runner (141 baseline
  + 12 new V046 tests: version, box-height content derivation,
  Absolute status row, explicit box/table heights, EnsureStatusBoxFits
  guard, third-row-inside-box geometry + extra margin, install >= 3
  live lines, uninstall >= 3 live lines, LiveLog-during-uninstall,
  DiagnoseAsync live streaming, MainForm streams-live-not-batched,
  third line present on open). The first full run caught 2 real
  failures — two older tests still asserted the literal
  `Padding(12, 12, 12, 12)` that 0.4.6 replaced with the
  `StatusBoxPadding` constant (now 16) — both updated to assert the
  constant, re-run green. `dotnet test` still does not work in this
  VM (testhost never connects, 90 s timeout, as in every version
  before) — canonical check still required on Windows.
- Binary check on the framework-dependent exe: MZ, PE32+ GUI,
  `requireAdministrator` in the manifest, title
  "v2rayN TUN DNS 修复 0.4.6", all three labels + "还没测过" +
  "点击下方按钮开始" present (UTF-16LE), "v2rayN TUN DNS 修复
  0.4.5" / "点击上方按钮开始" / "已刷新" absent.

### Packages

- Main: `v2rayN-DNS-Fix-0.4.6-alpha.zip` (792 KB), SHA-256
  `1bb5714945773119a1d7846c76749a5e81d57d1dcc2f1011a0d3f75ef526074d`
  — one file only (`DnsFix.exe`, 2,796,226 B, framework-dependent).
- Backup: `v2rayN-DNS-Fix-0.4.6-alpha-self-contained.zip` (60 MB),
  SHA-256 `fae9dd333d37e4ef09cf49f34eaa40ce423ebd5e46e790151d11afa265971351`
  — one file only (`DnsFix.exe`, 155,328,858 B, self-contained).
- 0.4.0–0.4.5 zips untouched.

### Honest gaps — needs li's Windows PC

The rendered window itself: the third line visible on open, the
box visibly bigger than the text, install/uninstall lines appearing
step by step, detection samples appearing one by one over the
~1 min diagnosis, four buttons, GUI install, CLI mode, service
from the single exe, GitHub click. The layout geometry and the
live-delivery paths are proven by execution; the rendered result
is the remaining proof, and li's screenshot is the check that
counts. I do not claim "checked, no problem" for the rendered window.

---
## 0.4.5 — third line is ONLY the state + the exact 异常/正常 rule (2026-12-10)

li corrected the third line twice, and the second correction
overrides the first — write down both, so nobody "fixes" it back:
- First he said: no 异常/正常, show the measured ms instead
  ("耗时 XXX ms"). That was implemented, then he corrected it.
- Then he said: "v2rayN TUN 检测结果：还没测过 / 异常 / 正常，
  就这么写把" — the status line is EXACTLY those three states,
  no number in it at all. "代码里滚动能看到数字" — the numbers
  live in the scrolling log below, that is where he reads them.
  This is what 0.4.5 ships.

### The exact rule — what counts as 异常, what counts as 正常

li asked, and this is the rule already established from his real
measurements (do not invent another one). One plain-Chinese line
for the delivery note: **测的是 antigravity.google. 的 A_AAAA，
2 次，A_AAAA 的 P95 不到 3,000 毫秒就是正常，到了 3,000 毫秒
或者查不到、超时了，就是异常；数字在下面滚动的日志里能看到。**

- Test: antigravity.google. (+ accounts.google.com), A_AAAA,
  2 samples per domain per kind, threshold 3,000 ms (the Smart
  diagnosis threshold from v0.2.2 onwards).
- 正常: A_AAAA P95 < 3,000 ms. On li's machine after the fix this
  is 1–2 ms.
- 异常: A_AAAA P95 >= 3,000 ms — before the fix about 11,000 ms
  (11,036 / 11,095 / 11,271 ms in his measurements) — OR any
  A_AAAA sample timed out / gave no answer (Success=false).
- P95 is DnsStats.Compute's percentile over the successful
  A_AAAA samples. With 4 samples (2 domains x 2) P95 == max, so
  the boundary is exactly the worst sample; the boundary test
  proves it: 2,999 ms = 正常, 3,000 ms = 异常, timeout = 异常.
- AAAA alone never decides, and "A" never decides — only the
  combined A_AAAA call the user feels. A standalone AAAA at
  11,045 ms with A_AAAA at 1–2 ms is 正常.

### Where the rule lives — one rule everywhere

- `SystemDiagnosis.JudgeAaaaa(samples, threshold)` is the single
  implementation (NotMeasured / Normal / Abnormal). It is used by
  BOTH `DiagnoseAsync` (its `Reproduced` flag — the Smart gate in
  `Engine.FixAsync` and `detect`) AND `GuiPresenter.Verdict`
  (which computes it from the samples, NOT from the
  `result.Reproduced` flag — a stale flag must never override
  measured evidence; a test proves a wrong flag cannot flip the
  verdict). So `fix`, `detect` and the window can never disagree
  about the same samples.
- Consequence, stated honestly: before 0.4.5, Reproduced was
  "any successful A_AAAA or AAAA sample >= threshold". A slow
  standalone AAAA alone used to reproduce; now it does not. That
  is intended per li's rule. On li's real data nothing changes:
  before the fix A_AAAA was 11,095 ms (异常 either way), after
  the fix 1–2 ms (正常 either way).
- `SlowSamples` / `IsReproduced` helpers are unchanged (their
  V022 tests still pass on li's numbers) — they list slow-sample
  evidence; they are not the judgement any more.

### What changed

- **Third status line**: values are exactly "还没测过" (before
  any test) / "异常" / "正常" — no ms, no "耗时". The initial
  label is "还没测过". A guard test fails the build if a
  measured verdict's StatusValue is anything else, or contains
  a number.
- **The log shows the numbers** (li: "代码里滚动能看到数字"):
  every sample is printed, success AND failure (a timed-out
  A_AAAA used to be silently dropped from the log — it is the
  thing that makes the verdict 异常, so it must be visible),
  then one line with the A_AAAA numbers the judgement is based
  on ("A_AAAA：4 次，P50 … ms，P95 … ms，失败 … 次"), then the
  one-line summary "检测结果：A_AAAA 耗时 11,095 ms" /
  "检测结果：A_AAAA 耗时 2 ms". The button-context conclusions
  stay in the log lines ("有问题，建议安装" / "还没修好" /
  "没问题，不用安装" / "已修好") — those are conclusions, not
  status-line verdicts.
- **Everything else from 0.4.4 unchanged**: renamed lines 1–2
  ("v2rayN TUN 开关状态" / "v2rayN TUN 补丁状态", values only
  开启/关闭), three-column alignment (name / colon / value),
  taller status box (36 px rows, 140 px box), window 780x740
  with 16 px bottom padding, single exe, no scripts folder, no
  "暂停 + 紧急恢复" link, no "已刷新。" line, no GitHub icon
  (pure text only), bottom note wraps fully, buttons 2x2, live
  terminal transcript with "点击下方按钮开始" placeholder.

### Verification (all done on Linux, 2026-12-10)

- Clean rebuild `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- **141/141 unit tests pass** via the reflection runner (134 baseline
  + 7 new V045 tests: version, three-states-only guard, boundary
  2,999/3,000, timeout = 异常, AAAA-alone never decides, verdict
  ignores a stale Reproduced flag, log shows numbers). `dotnet test`
  still does not work in this VM (testhost never connects) — canonical
  check still required on Windows.
- Packages: `v2rayN-DNS-Fix-0.4.5-alpha.zip` (792 KB), SHA-256
  `80592ea2595d46d5bf5fb754b14df2bf10a8652b7625a68a9c57db1887731c72`
  — one file only (`DnsFix.exe`, 2,793,154 B, framework-dependent);
  `v2rayN-DNS-Fix-0.4.5-alpha-self-contained.zip` (60 MB), SHA-256
  `18690016e4877e4989fa66067612d8f09edd027babd076a6fcf91fc0c0641fc8`
  — one file only (`DnsFix.exe`, 155,325,786 B, self-contained).
- Binary check on the framework-dependent exe: MZ + PE32+ GUI,
  `requireAdministrator` in the manifest, title "v2rayN TUN DNS
  修复 0.4.5", new third-line states present ("异常" / "正常" as
  bare StatusValue strings, "还没测过" initial label), no
  "异常，耗时" / "正常，耗时" in the presenter, no "点击上方按钮开始", no "已刷新".
- NOT verified (needs li's Windows PC — stated honestly, see §0.4.3
  for the essential problem): the rendered window itself, the three
  states on the third line, the P50/P95 log line, the four buttons,
  GUI install, CLI mode, service from the single exe, GitHub click.

## 0.4.4 — li's FINAL wording for the three status lines + taller box + taller window (2026-12-10)

li's 0.4.3 screenshot (red arrows) + final message: rename lines 1
and 2, keep line 3, make the status box taller, and fix the bottom
that was STILL occluded.

### What changed

- **Line 1 renamed: "v2rayN TUN 开关状态"** — whether the v2rayN
  software's TUN itself is on or off. Value ONLY "开启" / "关闭".
- **Line 2 renamed: "v2rayN TUN 补丁状态"** — whether the patch is
  currently running. Value ONLY "开启" / "关闭".
- **Line 3 unchanged: "v2rayN TUN 检测结果"** — li: "这里很不错".
  Value "还没测过" before any test, or after a click the result of
  that test ("异常，耗时 11,095 ms" / "正常，耗时 2 ms"), which also
  scrolls in the log. The old labels ("v2rayN TUN 目前状态",
  "v2rayN 补丁服务状态") are gone from the UI code entirely
  (MainForm.cs + GuiPresenter.cs); the only remaining mention in the
  whole src tree is the historical root-cause comment in
  StatusLayout.cs describing what was wrong in 0.4.0–0.4.2.
- **Status box taller (li: "这个框框上下再拉高一些")**: row height
  28 -> 36 px, box top/bottom padding 8 -> 12 px. StatusBoxHeight
  108 -> 140 px (3*36 + 24 + 2 + 6). The three lines are spaced out,
  not cramped.
- **Window taller, bottom padding its own constant (li: "目前最下方
  还是有文字遮挡")**: 780x700 -> 780x740, and the padding below the
  GitHub row is now `WindowLayout.BottomPadding = 16` px (was
  RootPadding 12, shared with the sides). The root table's bottom
  padding is 16 px in the real form, not just in the layout model.
  The log box is still the only flexible row — it gives up room,
  never the status box, buttons, note, or GitHub row.
- **Alignment mechanism UNCHANGED from 0.4.3** (three columns: name
  / colon alone / value, by construction). The new names have
  different lengths, so the name-column width changes — the V044
  tests re-execute StatusLayout with the new labels and still demand
  EXACT equality (ColonLeft, ColonRight, ValueLeft equal for all
  three rows; a 1 px difference fails).

### Verification (all done on Linux, 2026-12-10)

- Clean rebuild `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- **134/134 unit tests pass** via the reflection runner (128 baseline
  + 6 new V044 tests: version, final wording + old labels gone from
  UI, values only 开启/关闭, taller box, alignment re-executed with
  new labels, 16 px bottom padding + 740 px window). `dotnet test`
  still does not work in this VM (testhost never connects) — canonical
  check still required on Windows.
- Packages: `v2rayN-DNS-Fix-0.4.4-alpha.zip` (791 KB), SHA-256
  `e6f050ae79a76a1ffca117b35cb520dca2fcb63cf6743a6b588c37ca4abd6c79`
  — one file only (`DnsFix.exe`, 2,791,106 B, framework-dependent);
  `v2rayN-DNS-Fix-0.4.4-alpha-self-contained.zip` (60 MB), SHA-256
  `e3e16a8b37b05784a48d788e3116f14012ebe30fcdfa2e7aa21dfdf4b6d476ef`
  — one file only (`DnsFix.exe`, 155,323,738 B, self-contained).
- Binary check on the framework-dependent exe: MZ + PE32+ GUI,
  `requireAdministrator` in the manifest, title "v2rayN TUN DNS
  修复 0.4.4", new labels present ("v2rayN TUN 开关状态",
  "v2rayN TUN 补丁状态", "v2rayN TUN 检测结果"), old labels absent,
  no "点击上方按钮开始", no "已刷新".
- NOT verified (needs li's Windows PC — stated honestly, see §0.4.3
  for the essential problem): the rendered window itself, the three
  renamed lines, the taller status box, the GitHub row with 16 px
  below it, the four buttons, GUI install, CLI mode, service from
  the single exe, GitHub click. The layout geometry is proven by
  execution; the rendered result is the remaining proof, and li's
  screenshot is the check that counts.

## 0.4.3 — the essential problem, owned + fixed fundamentally (2026-12-10, FINAL)

li, rightly frustrated: "you know the problem, why can you not solve
it — think seriously about the essential problem and solve it."

### The essential problem — owned, not hidden

Every version so far was built and "checked" on a Linux VM that
cannot render a Windows WinForms window. There is no Wine, no Mono,
and no WindowsDesktop runtime here (`dotnet --list-runtimes` shows
only Microsoft.NETCore.App / AspNetCore.App) — so this VM cannot
render the window at all, in any way. All the alignment / overlap
"checks" in 0.4.0–0.4.2 were code math and unit tests, never a
rendered window. That is why the same defects kept coming back on
li's real machine after each "fixed" delivery: the process was
blind, and each fix was another tweak to the same blind process.
0.4.3 does not claim "checked, no problem" for anything not
actually seen rendered. What is verified here is: clean build,
121+ tests executed (see below), and layout geometry executed from
the SAME layout constants MainForm builds from (StatusLayout +
WindowLayout in Core) — the geometry is proven; the pixels on li's
screen still need his screenshot to confirm. That sentence is the
honest status, and it is also written in MainForm.cs and in the
0.4.3 tests.

### ROOT CAUSE 1 — the colons never lined up

Three separate name labels, each with a different text length
("v2rayN TUN 目前状态" vs "v2rayN 补丁服务状态" vs "v2rayN TUN
检测结果"), in a proportional font (Microsoft YaHei / Segoe UI —
narrow Latin "v2rayN" letters, wide Chinese characters, every
character a different width). In 0.4.0–0.4.2 the colon lived INSIDE
the name label, so the colon's X = label start + text width, and
the three texts have different widths — the colons landed at
different X no matter how the labels were aligned. Right-aligning
the whole label SHOULD have fixed it, but 0.4.1/0.4.2 proved it
does not hold reliably in WinForms when AutoSize/Dock/Anchor
interact: the label's Right edge is not actually the column's right
edge on li's machine, so the screenshot still showed colons apart.
Telling the builder to "right-align" again is not a fix.

FUNDAMENTAL FIX — stop putting the colon inside the name label.
The status table now has THREE columns (StatusLayout in Core):
- Column 1: name only, WITHOUT colon, right-aligned.
- Column 2: the colon alone ("："), its own fixed-width column,
  centred — all three colons sit in the SAME column, so they are on
  the same vertical line BY CONSTRUCTION, regardless of name length
  or font.
- Column 3: value only, left-aligned — all values start at the same
  X BY CONSTRUCTION.
Alignment no longer depends on text width, font, or label AutoSize
at all. The test executes StatusLayout and demands EXACT equality:
ColonLeft equal for all three rows, ValueLeft equal for all three
rows, NameRight == ColonLeft, ColonRight == ValueLeft. A 1 px
difference fails the build.

### ROOT CAUSE 2 — the bottom always overlapped

The window used FIXED pixel heights. The bottom note wraps to TWO
lines ("如 v2rayN 官方已修复此问题，请先点「卸载 TUN 补丁」，/
再删除这个 exe 文件，即可清理干净。"), but the space reserved
for it was sized for ONE line, so the second line spilled down into
the GitHub row below it — and the GitHub row was then clipped by
the window's bottom edge, because the total content height was
larger than the fixed window height (780×640). Lengthening the
window by a few pixels each time cannot fix it: the overlap comes
from the layout math, not from the window being a few pixels short.

FUNDAMENTAL FIX — stop using fixed pixel heights for the bottom
area. The whole window is ONE vertical TableLayoutPanel with
AutoSize rows: status box (auto height) → log box (the ONLY
flexible row, Percent 100) → buttons (fixed) → bottom note
(AutoSize, height grows to fit its 2 wrapped lines) → GitHub row
(AutoSize, pure text only, 1 line) → bottom padding. Each row gets
exactly the height its content needs, no row can spill into the
next, no overlap BY CONSTRUCTION. The window is also taller on
purpose — 780×700 (WindowLayout.FormWidth x FormHeight) — and the
log box is the only row that gives up room. WindowLayout (Core) is
the single source of truth for these numbers; MainForm builds its
root table from the same constants, and the tests EXECUTE
WindowLayout.Layout: rows sequential (each Top = previous Bottom),
no two rows' rectangles intersect, note.Bottom &lt;= GitHub.Top,
GitHub.Bottom + 12 px &lt;= client height, log height &gt;= 120 px.

### GitHub row — pure text only (li)

The hand-drawn icon is deleted entirely — no icon control, no
drawing method, no empty icon control left that could overlap the
note. Bottom-centre row is pure text only: "GitHub 项目仓库",
centred, blue link, clicking it opens
https://github.com/johnnyliat. That is all.

### Placeholder direction — one more concrete bug li spotted

The log placeholder said "点击上方按钮开始，运行结果会在这里
滚动显示。" — WRONG DIRECTION: the buttons are BELOW the log box,
not above it. Changed to "点击下方按钮开始，运行结果会在这里滚动
显示。" Every other direction word in the UI was checked against
the real layout the same way: GuiPresenter's "上面「补丁服务状态」"
is CORRECT (the status box is above the log box where that line
appears); no other 上方/下方/上面/下面/左边/右边 string exists in
the GUI's user-facing text.

### Verification (all done on Linux, 2026-12-10)

- Clean rebuild `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- **128/128 unit tests pass** via the reflection runner (121 baseline
  + 7 new V043 tests, incl. the executing three-column pixel test,
  the executing WindowLayout no-intersection test, and the
  direction-word audit). `dotnet test` still does not work in this VM
  (testhost never connects) — canonical check still required on Windows.
- Packages: `v2rayN-DNS-Fix-0.4.3-alpha.zip` (791 KB), SHA-256
  `e92da302906b151813c7c19291c4dc874430e20b5fb7649d888fd01c813d8e74`
  — one file only (`DnsFix.exe`, 2,791,106 B, framework-dependent);
  `v2rayN-DNS-Fix-0.4.3-alpha-self-contained.zip` (60 MB), SHA-256
  `4dbf26d82acba14dc57b46e7d546282ee158a4ea6c74a8fff43f8431d1280f92`
  — one file only (`DnsFix.exe`, 155,323,738 B, self-contained).
- Binary check on the framework-dependent exe: MZ + PE32+ GUI,
  `requireAdministrator` in the manifest, title "v2rayN TUN DNS
  修复 0.4.3", three-column status labels present (names without
  colon, three "：" colon labels), no GitHub icon code, no
  "点击上方按钮开始", no "已刷新".
- NOT verified (needs li's Windows PC — stated honestly, see the
  essential problem above): the rendered window itself, the three
  colons on his screen, the bottom note + GitHub text row with no
  overlap, the four buttons, GUI install, CLI mode, service from
  the single exe, GitHub click. The layout geometry the window is
  built from is proven by execution; the rendered result is the
  remaining proof, and li's screenshot is the check that counts.

## 0.4.2 — li's 0.4.1 screenshot defects, 100% alignment (2026-12-10, FINAL)

li's 0.4.1 screenshot showed four defects, then three follow-ups.
Everything below is in this version; 0.4.0/0.4.1 zips are kept
untouched. Core Engine / NRPT logic is UNCHANGED — only the GUI shell
and two user-facing strings changed.

### 1. Status colons 100% aligned, in pixels (li: "这三个必须100%对齐")

- ALL THREE rows are in ONE two-column TableLayoutPanel. Labels:
  "v2rayN TUN 目前状态：" / "v2rayN 补丁服务状态：" /
  "v2rayN TUN 检测结果：" (final short label — li renamed it twice:
  "v2rayN TUN IPV6 DNS问题检测结果：" then "v2rayN TUN 问题检测
  结果：" then "v2rayN TUN 检测结果：". The old labels are gone from
  the UI; only BUILD.md history mentions them). Values: "开启/关闭" /
  "开启/关闭" / "还没测过" / "异常，耗时 XXX ms" / "正常，耗时 XXX ms"
  (real measured A_AAAA ms; the third line's real values were NEVER
  "关闭" — li only used "关闭" in all three lines as a placeholder
  to show the alignment).
- 0.4.1 relied on Dock=Fill + TextAlign=MiddleRight. li's screenshot
  still showed the colons not lining up, so 0.4.2 positions by
  ANCHORING: every name label is AutoSize=true + Anchor=Right, every
  value label AutoSize=true + Anchor=Left, label column one fixed
  Absolute width = widest measured name + 10 px. A right-anchored
  label's right edge IS the column's right edge, so label.Right is
  identical for all three rows by construction.
- MEASUREMENT, not eyeballing: `StatusLayout` (Core, no WinForms
  dependency) is the single source of truth — MainForm builds its
  table from `StatusLayout.NameColumnWidth` + `StatusLayout.RowHeight`
  (28 px, same font, same height all rows). The test
  `StatusLayout_PixelEquality_LabelRight_And_ValueLeft_Exact` EXECUTES
  that production math on several width triples and demands EXACT
  equality: label.Right equal for all three rows, value.Left equal
  for all three rows, label.Right == value.Left, all row heights 28.
  A 1 px difference fails the build. (WinForms itself cannot run on
  this Linux VM, so the rendered window is still li's to verify —
  the test proves the geometry the window is built from.)
- A visual-grounding measurement of li's 0.4.1 screenshot actually
  put the two colons at x=417 and x=418 (of 1000) — essentially the
  same pixel — but li sees them as misaligned, so the mechanism was
  changed anyway and is now anchored, not argued about.

### 2. Window taller — GitHub row no longer clipped

- 0.4.1: Size 660x560 clipped the GitHub row to a black blob at the
  window's bottom edge (grounding: icon at y=954/1000, text
  invisible). 0.4.2: Size 780x640. Layout budget (test computes it
  from the declared numbers): client height ≈ 600; fixed rows +
  status box (3x28 + padding/border/margin = 108) + root padding =
  316, leaving ~284 px for the log (minimum 120). The GitHub row
  ends 12 px above the client bottom (root Padding) — fully visible,
  icon + text, with space below. The log box gave up the room, not
  the status box or the buttons.
- Whole window as ONE aligned column (li's follow-up): status box,
  log box, buttons, note and GitHub row are all Dock=Fill children
  of the same single-column root table with the same 12 px Padding,
  so they share the same left/right edges — no ragged edges.

### 3. Blue line + empty log box

- Root cause: the log TextBox had focus on open (first tab stop),
  Fixed3D border + focus = the blue line across the window, and a
  blinking caret in an empty box. Fix: BorderStyle FixedSingle,
  TabStop=false, HideSelection=true, focus goes to the "检测 TUN
  是否有问题" button on load. On open the box shows ONE grey
  placeholder line — "点击上方按钮开始，运行结果会在这里滚动显示。"
  — display-only, NOT in the LogBuffer, cleared by the first real
  output line.

### 4. "暂停 + 紧急恢复" link deleted (li)

- No link, no replacement, no handler (`OnPauseAsync` deleted).
  The space is a clean 12 px gap between the log box and the
  buttons. Emergency recovery stays via CLI only:
  `DnsFix.exe emergency-recover` (Core PausePreview/PauseAndRecover
  untouched, tests still cover them).
- CAUGHT DURING THIS BUILD: the uninstall-failure message in
  GuiServiceControl still said "先点暂停 + 紧急恢复再试一次" —
  pointing at a button that no longer exists. Fixed to point at the
  CLI (`DnsFix.exe emergency-recover --apply`), with a guard test so
  it can never come back. The CLI help banner also said 0.4.1 —
  fixed to 0.4.2.

### Verification (all done on Linux, 2026-12-10)

- Clean rebuild `dotnet build -c Release --no-incremental`: **0 warnings, 0 errors**.
- **121/121 unit tests pass** via the reflection runner (113 baseline
  + 8 new V042 tests, incl. the executing pixel-equality test).
  `dotnet test` still does not work in this VM (testhost never
  connects) — canonical check still required on Windows.
- Packages: `v2rayN-DNS-Fix-0.4.2-alpha.zip` (790 KB), SHA-256
  `ca68cf6eb46a5f8c1bd14b46cc4616351ad4144c56f78303adec1ed6c349c9ee`
  — one file only (`DnsFix.exe`, 2,788,034 B, framework-dependent);
  `v2rayN-DNS-Fix-0.4.2-alpha-self-contained.zip` (60 MB), SHA-256
  `2f373d77247a1c7aac9c8e9ed5e014427d4c77fc4585b65ea2b2f01eca157da8`
  — one file only (`DnsFix.exe`, 155,320,666 B, self-contained).
- Binary check on the framework-dependent exe: MZ + PE32+ GUI,
  `requireAdministrator` in the manifest, title "v2rayN TUN DNS
  修复 0.4.2", new third label present, old labels / "先点暂停 +
  紧急恢复" / "已刷新" absent.

## 0.4.1 — ONE exe + li's screenshot fixes (2026-12-10, FINAL)

## 0.4.1 — ONE exe + li's screenshot fixes (2026-12-10, FINAL)

li's questions on the 0.4.0 zip ("why are there two exes, can it not be
one? what is the scripts folder for?") plus his screenshot feedback and
later clarifications. Everything below is in this version; 0.4.0 zips
are kept untouched. No PR, nothing submitted to GitHub. Core Engine /
NRPT logic is UNCHANGED — only the packaging, the GUI shell and the
presenter text changed.

### One exe (li: "why are there two exes, can it not be one?")

- The old `DnsFix` CLI project is DELETED from the solution; the only
  app project is `DnsFixGui`, renamed to AssemblyName `DnsFix`. The
  Worker (service host) moved into it. One project, one exe:
  `DnsFix.exe` (framework-dependent 2,789,058 B; self-contained
  155,321,690 B).
- Double-click (no arguments) = GUI window. PowerShell with arguments
  = CLI, exactly like the old `DnsFix.exe`: detect / fix / unfix /
  install / uninstall / status / emergency-recover / --service. The
  service runs from this same exe (`binPath = "<exe>" --service`).
- WinExe + AttachConsole(-1), not a console-subsystem exe: a console
  exe would flash a black window on every double-click, and li would
  notice. WinExe has no console of its own; the CLI path attaches to
  the PARENT console before any Console use, falling back to
  AllocConsole only with no parent console. GUI mode never attaches.
- The mode decision lives in Core (`CliDispatch.ModeFor`, `Gui` /
  `Service` / `Cli`) so it is REALLY unit-tested (the GUI project
  targets Microsoft.WindowsDesktop.App and cannot even load on this
  Linux VM, so a dispatch function living there could only be checked
  by reading its source). `Program.Main` just switches on it.
- Install copies ONLY this single exe to Program Files (tested: a
  folder holding only `DnsFix.exe`, no second exe, passes the exe
  check). Uninstall deletes service + rule + Program Files folder.
- No scripts folder in the zip: `scripts/DnsFix-Minimal.ps1` stays in
  the workspace (not deleted) but is NOT shipped. Both zips contain
  exactly ONE file: `DnsFix.exe`. The self-contained backup zip also
  contains only the one exe — the 5 WPF native DLLs from 0.4.0's
  backup zip are NOT shipped: WinForms does not load them (they are
  WPF satellite libs). If the self-contained exe ever fails to start
  on li's machine, those DLLs are the first suspect — tell me.

### Status box — three lines in one bordered panel

- One bordered `Panel` (`BorderStyle.FixedSingle`, 12 px padding,
  `SystemColors.ControlLight` background) holding all three lines,
  like the log box below it. No gradients, no custom colours, no
  animations. The root row for the box is AutoSize (height follows
  content); the other rows are fixed heights (links 24, buttons 104,
  note 40, github 24) so nothing below can overlap.
- Lines 1–2 stay in their aligned two-column table (name column
  measured from the two real labels + 6 px, names right-aligned so
  the "：" ends at the same X, values left-aligned so they start at
  the same X, same 11 pt for label and value — the Bold on the value
  labels is GONE, it made the lines look uneven).
- Line 3 is li's exact label: `v2rayN TUN IPV6 DNS问题检测结果：`.
  It is a SEPARATE full-width row below the table inside the same
  box — NOT forced into the two-column table, or its long label would
  push the first two values far right. One label, label + result in
  a single text, `MaximumSize` 600 px so it wraps to a second line
  inside the box instead of truncating. Values (plain Chinese):
  `还没测过` before any test, `异常，耗时 11,095 ms` when slow,
  `正常，耗时 2 ms` when fast (real measured A_AAAA ms). The log
  carries the same one-line summary after each diagnosis.

### Are the two buttons the same test? YES (li asked, and he is right)

- Button 3 `检测 TUN 是否有问题` and button 4 `检测 TUN 是否修复好`
  run the SAME measurement: antigravity.google., A_AAAA, 3,000 ms
  threshold, 2 samples per kind. There is ONE measurement path
  (`SystemDiagnosis.DiagnoseAsync` + `GuiPresenter.Verdict`); the
  mode only changes the CONCLUSION text. Proven by test: the short
  result (`StatusValue`) is identical for both modes on the same
  samples, while the log conclusion differs (slow before install =
  "有问题，建议安装"; slow after install = "还没修好"; fast before =
  "没问题，不用安装"; fast after = "已修好"). Button 4 was renamed
  from `复检是否修好` to `检测 TUN 是否修复好` so the two buttons
  read as a symmetric pair, same structure, same length.

### Middle window = live terminal transcript (li: "只需要每次点击滚动即可")

- The Engine now fires a `LiveLog` event on every `Log()` line —
  the same lines that go to the service's diagnostic.log and to the
  CLI console (Probe / Diagnosis / Applied / rule removed / service
  deleted / errors). The GUI subscribes and marshals to the UI thread
  (`BeginInvoke`), so each click's real output appears live, scrolling
  like a console. Diagnosis clicks also show the raw sample timings
  first (same as CLI `detect` prints), then the plain-Chinese verdict
  and the one-line summary `检测结果：异常，耗时 11,095 ms` /
  `检测结果：正常，耗时 2 ms`.
- The GUI writes NO log file and never opens one: the "查看日志文件"
  link and its dialog are deleted, the log-file seeding on open is
  deleted, the file-polling (`AppendLogFileDelta`) is deleted. The
  transcript starts EMPTY when the window is reopened — that is by
  design, li does not need history. The Windows service keeps its own
  minimal diagnostic.log for debugging; the window never reads it.
  (`GuiServiceControl.ReadLogTail` remains in Core for service
  debugging only, with its two tests; the GUI does not call it.)
- Append-only while open, auto-scroll to the newest line, 500-line
  cap with bulk trim (unchanged from 0.4.0).

### The other screenshot fixes (kept from the 0.4.1 brief)

- Bottom note wraps to two lines (explicit line break, fixed 40 px
  row): full text visible — "如 v2rayN 官方已修复此问题，请先点
  「卸载 TUN 补丁」，再删除这个 exe 文件，即可清理干净。" Text was
  NOT shortened to fit one line.
- GitHub icon: REDRAWN and put LEFT of the text on the SAME centred
  line (icon + text in one row, icon added first). The 0.4.0 mark was
  one solid black ellipse filling the box — a blob. The new mark has
  a smaller round head, separate ears, and two WHITE eye dots on a
  transparent background, which is what makes the cat head readable
  at 16 px. Clicking icon OR text opens
  https://github.com/johnnyliat. If it still reads as a blob on li's
  screen, the fallback is text link only — say so and I will drop it.
- No "已刷新。" line (only a doc comment in MainForm.cs mentions the
  words, to record that the line was removed). No ✓/✗ anywhere in
  the UI (same: only a doc comment mentions them).
- No flicker (unchanged from 0.4.0): double-buffering on the form,
  the layout tables and the log box; `SetTextIfChanged` — status
  lines only change when the value changes; the 5 s timer is a LIGHT
  refresh only (scan + NRPT list, no DNS timings, never touches the
  buttons, never clears the log); buttons are disabled ONLY while a
  real operation runs.

### Verification (Linux, 2026-12-10) — FINAL

- `dotnet build DnsFix.sln -c Release --no-incremental`: **0 warnings,
  0 errors**.
- **113/113 unit tests pass** (reflection runner; `dotnet test` does
  not work in this Linux VM). 0.4.1 added 16 tests: single-exe
  dispatch (real `CliDispatch` execution, not source scan), GUI
  no-args path, install copies only the single exe, status alignment
  (right-aligned names, no bold, third line full-width + wraps),
  button 4 rename, GitHub icon left of text + redrawn, live
  transcript (event fires + file also gets the line; GUI has no log
  link / no file seeding), both buttons same measurement.
- 35-point checklist run against the built code and zips: all pass
  (the only "已刷新" / "✓/✗" hits in MainForm.cs are `///` doc
  comments recording their removal, not UI strings; the binary check
  confirms MZ header + `requireAdministrator` + the long third-line
  label + button 4 text, and the absence of the old button text).
- Publishes: framework-dependent single-file `DnsFix.exe` 2,789,058 B
  (GUI PE32+, requireAdministrator in manifest, AttachConsole
  present); self-contained single-file 155,321,690 B.
- Zips (0.4.0 zips untouched):
  - `v2rayN-DNS-Fix-0.4.1-alpha.zip` (791 KB), SHA-256
    `8a6a64a68989ebcc3fc6f1de73fb0a13a3d2fe1d4d56cbf5e8a8c639a23d7b59`
    — contents: exactly `DnsFix.exe`.
  - `v2rayN-DNS-Fix-0.4.1-alpha-self-contained.zip` (60 MB), SHA-256
    `7ca75061e3e8c4a38b005ed3d53b36996de1e3ef210f5981dec750bca8090993`
    — contents: exactly `DnsFix.exe`.
- NOT verified (needs li's Windows PC): the window itself, the four
  buttons, single-file install from the GUI, CLI mode from PowerShell
  (`DnsFix.exe detect` etc. on the single exe), the service running
  from the single exe, the GitHub click, and the icon at 16 px on his
  screen. The CLI could not even be smoke-tested here: the merged exe
  targets Microsoft.WindowsDesktop.App, which does not exist on Linux
  (framework-dependent run fails with "No frameworks were found").
  The dispatch logic itself is unit-tested; the Windows run is the
  remaining proof.

# v2rayN TUN DNS Fix — Build & Verification (V0.4)

Version 0.4.1 · C# / .NET 8 · Windows 10/11 x64 only · Win7 dropped by design.

## 0.4.0 — GUI redesign + single-file exe (2026-12-10)

li tested 0.3.0 on his real Windows 11 machine and sent a screenshot
with feedback. This is a redesign, not a patch: new 4-button layout,
two-line status panel, scrolling log, no flicker, and ONE exe to
download. No PR, nothing submitted to GitHub. Core Engine / NRPT logic
is UNCHANGED (reuse, not rewrite) — only the GUI shell, the presenter
text, and the install file-copy path changed.

### New layout (top to bottom)

1. **Status panel — three aligned rows:** `v2rayN TUN 目前状态：开启/关闭`,
   `v2rayN 补丁服务状态：开启/关闭`, `上次检测：…`. Exact wording is
   li's. No ✓/✗ anywhere (li: the text alone is clear enough).
   Alignment: a TableLayoutPanel with two columns — the name column is
   a fixed width measured at runtime from the actual labels
   (`TextRenderer.MeasureText`, widest of the three names + 6 px), the
   value column takes the rest. Name labels are right-aligned WITH the
   "：" inside them, so all colons line up at the column's right edge
   and all values start at the same X (the value column's left edge).
   No spaces are used for alignment (font-dependent, breaks). Because
   both value labels live in the same table column, they have the same X
   by construction in any font or size; li's Windows run is the visual
   confirmation (WinForms cannot run on this Linux VM).
2. **Scrolling log** — read-only multiline box, append-only, auto-scroll
   to the latest line. Shows the same lines the CLI prints (detect /
   diagnosis / applied / removed / errors) plus the service log tail
   (seeded with the last 50 lines of `%ProgramData%\v2rayN-DNS-Fix\
   diagnostic.log` on open, then only new lines). Cap: 500 lines, bulk
   trim from the top to 400 when crossed (`LogBuffer`, Core, tested).
3. **Secondary links under the log** (small, NOT main buttons):
   `暂停 + 紧急恢复` and `查看日志文件`. 恢复服务 has no button any
   more: 安装 folds it in (service installed but stopped → start it
   first, then fix once).
4. **Four main buttons, 2x2, same size:** 安装 TUN 补丁 / 卸载 TUN 补丁 /
   检测 TUN 是否有问题 / 复检是否修好.
5. **Bottom note** (li's wording, one necessary change — see below):
   "如 v2rayN 官方已修复此问题，请先点「卸载 TUN 补丁」，再删除这个
   exe 文件，即可清理干净。"
6. **GitHub link, centred at the very bottom:** a small hand-drawn mark
   (two ears + round head, system text colour, drawn with
   System.Drawing at runtime — no image file, no download, no library)
   + LinkLabel "GitHub 项目仓库". One constant at the top of MainForm.cs:
   `RepoUrl = "https://github.com/johnnyliat"` — li's profile, which
   EXISTS today, so clicking it works now. When he publishes the repo,
   replace that ONE line with the repo URL
   (e.g. `https://github.com/johnnyliat/v2rayN-DNS-Fix`); no other code
   change. Click opens the system default browser
   (`Process.Start`, `UseShellExecute = true`, fire-and-forget); if the
   browser fails to open, the URL goes to the log instead of freezing
   the window. No "not published yet" message — the profile link works.

### Buttons 3 and 4 are NOT the same test (li's clarification)

- **Button 3 — 检测 TUN 是否有问题 (BEFORE install):** Smart diagnosis
  (antigravity.google. first, A_AAAA, threshold 3,000 ms). Slow →
  "有问题，A_AAAA 约 11,095 毫秒，建议安装"; fast → "没问题，不用安装".
- **Button 4 — 复检是否修好 (AFTER install):** the SAME measurement,
  a DIFFERENT judgment. Fast now → "已修好，A_AAAA 约 2 毫秒"; still
  slow → "还没修好，A_AAAA 仍约 11,095 毫秒" + what to do next
  (check the service line, install once more). Label is exactly
  "复检是否修好" — li: "复检不准", that wording is unclear.
- Implementation: one measurement path, two conclusion texts via
  `GuiPresenter.DiagnoseMode` (`BeforeInstall` / `AfterInstall`) passed
  into `GuiPresenter.Verdict`. Both results appear in the log AND in
  the "上次检测" status line, so he never has to scroll to find them.
  Tests prove both modes with li's real numbers (11,095 ms → problem /
  not fixed; 2 ms → no problem / fixed; TUN off → "测不了" in both
  modes; inconclusive → "没测出来", never claims fixed).
- Detection only: neither button writes a rule. Install is the only
  button that writes one (plus the service reconcile, as before).

### Are the words and functions enough? (li asked)

Yes. The 4 buttons + 2 status lines + "上次检测" + scrolling log +
bottom note cover the whole flow: detect problem → install → verify
fixed → uninstall cleanly, with the current state always visible.
One idea ADDED, nothing removed: the "上次检测" line
(e.g. "上次检测：A_AAAA 2 毫秒，已修好"), so the button 3/4 results
stay visible without scrolling. Nothing else was added — no extra
buttons to fill space, no extra polling (the 5 s light refresh was
already there and now skips all UI work when nothing changed).

### Flashing — root cause, confirmed by reading 0.3.0 MainForm.cs

All three suspected causes were real, plus one more:

1. **CONFIRMED — buttons disabled + re-enabled on EVERY 5 s tick.**
   `RefreshAsync` called `SetBusy(true)` at entry and `SetBusy(false)`
   in `finally`; `SetBusy` called `SetButtonsEnabled`, which set
   `Enabled` on all six buttons twice per tick. Every enable/disable
   repaints the button, so all six visibly greyed out and back every
   5 seconds. This was the main visible flicker.
2. **CONFIRMED — the status line flipped twice per tick.**
   `SetBusy(true, "正在检查…")` then `_status.Text = "已刷新。"`:
   the label repainted twice on every tick, forever.
3. **CONFIRMED — the detail box was cleared and refilled per refresh.**
   `_detail.Text = string.Join(...)` rebuilt the whole multiline box
   on every refresh; any changed line repainted the entire box and
   reset its scroll position. (Whether the Text setter short-circuits
   an identical string does not matter: the design itself repaints the
   whole box whenever anything changes.)
4. **CONFIRMED — no double-buffering anywhere.** No `DoubleBuffered`
   assignment on the form or any control in 0.3.0.
5. Checked and NOT a cause: no control was re-created on refresh
   (0.3.0 built them once in the constructor); the timer never
   overlapped a refresh (`_busy` guard); the light refresh already
   skipped DNS timings.

Fixes in 0.4.0 (all in MainForm.cs + Core `LogBuffer`):
- Refresh never touches the buttons. Buttons are disabled ONLY while
  a real operation runs (install / uninstall / detect / recheck /
  pause). A light refresh runs with no `SetBusy` at all.
- `SetTextIfChanged`: a control's Text is assigned only when the new
  text differs; the light refresh compares the computed status lines
  with the shown ones and skips ALL UI updates when identical.
- The log is append-only (`LogBuffer`, cap 500, bulk trim to 400):
  normal appends use `TextBox.AppendText` and never touch existing
  text; only a cap-crossing rebuilds the box once (about once per 100
  appended lines in a long session).
- Double-buffering on: the form, the log box (subclass — `TextBox.
  DoubleBuffered` is protected), and the layout panels (subclassed
  `TableLayoutPanel`).
- Log-file tail: skipped entirely when the file's length + write time
  are unchanged, so the timer costs ~nothing when the service is idle.

### "已刷新。" is removed (li 2026-12-10: it says nothing, looks annoying)

There is no "已刷新。" string in 0.4.0 — not in the status area, not
in the log. Refresh silently updates the two status lines and the log;
a refresh with no change shows nothing new. The same rule applies to
every operation: a line appears only when it tells him something new
(installed / removed / problem found / fixed / error). A test
(`NoRefreshedLine_Anywhere`) scans the Gui + Core sources for the
string used as a shown string literal — comments documenting the
removal are skipped — and fails if it ever comes back; a missing
source location fails the test too, so the guard cannot silently skip.

### Single-file exe — decision + sizes

- **Main (framework-dependent single-file):** `DnsFixGui.exe` 637,348 B
  — literally ONE exe, no DLLs beside it. Needs the .NET 8 Desktop
  Runtime, which li has (8.0.22). `DnsFix.exe` (CLI) is also published
  single-file, 3,117,186 B, so the main zip is TWO single exes + the
  5 KB minimal script, no folders, no DLLs. Total zip 1,187,019 B.
- **Backup (self-contained single-file):** `DnsFixGui.exe` 153,973,017 B
  — one exe PLUS 5 small native DLLs that must sit beside it
  (`D3DCompiler_47_cor3.dll`, `PenImc_cor3.dll`,
  `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll`,
  `wpfgfx_cor3.dll`; ~8 MB together). .NET single-file cannot bundle
  these WinForms/WPF native components, so they stay loose — the exe
  is still the only thing to double-click. Zip 65,940,113 B (compresses
  well). Backup only, if .NET 8 is ever missing.
- The task's "~70-80 MB" estimate for the self-contained backup was
  the CLI-only size; the GUI's WindowsDesktop runtime makes it ~154 MB
  (same reason 0.3.0's self-contained folder was 163 MB). Honest size,
  documented, backup only.
- **Why TWO exes in the main zip, not one exe that does everything:**
  making `DnsFixGui.exe` also the CLI (`AttachConsole` for PowerShell
  output) and the service host (hosting the Worker in a WinExe) would
  have changed the service binary from `DnsFix.exe` — the exact path li
  verified working in 0.2.3 (auto-add/remove 11:35–11:36) — to an
  unverified one, and added console-attach quirks to li's CLI test
  flow (`.\DnsFix.exe detect` etc., unchanged in 0.4.0). Two single-file
  exes keep every verified path verified: double-click the GUI exe for
  daily use, the CLI exe for PowerShell, the service still runs
  `DnsFix.exe --service`. The "one exe" idea is honoured where it
  matters: one exe to download, put in the v2rayN folder, double-click.
- **Install from the GUI is single-file-aware** (`ServiceInstaller.
  Install(..., singleFileExe:)`): it copies ONLY `DnsFix.exe` into
  `C:\Program Files\v2rayN-DNS-Fix\` and verifies that one file. The
  0.2.3 whole-folder copy must NOT run here — the GUI's folder IS the
  v2rayN folder, and copying it whole would copy v2rayN.exe and the
  cores into Program Files. `IsOursInstallDirectory` now also accepts
  `DnsFixGui.exe` as ours.
- **Near-miss caught during this build (CLI install):** the CLI's own
  `install` still used the whole-folder path, which would have failed
  (or worse) from a single-file CLI sitting in the v2rayN folder.
  Fixed before packaging: `ServiceInstaller.ResolveSingleFileExe`
  (single-file = `DnsFix.exe` present, `DnsFix.dll` absent beside it)
  picks the copy mode at runtime; the CLI copies only its own exe when
  single-file, the whole folder when folder-published. Tested both
  ways. The failure mode without the fix would have been a refusal
  ("missing DnsFix.dll…"), not a bad copy — but li's `install` from
  PowerShell would have broken, so it is fixed, not just documented.

### Bottom-note wording change (deliberate, flagging it)

li's wording said "再删除本文件夹". In 0.4.0 there IS no folder: the
single exe sits directly in the v2rayN folder. "本文件夹" there would
mean the v2rayN folder itself — deleting it would delete v2rayN. The
shipped wording is therefore "再删除这个 exe 文件", one word changed,
same meaning, still short and clear. If li prefers his exact wording,
the constant is `BottomNote` at the top of MainForm.cs.

### Looks — what was done, what was deliberately NOT done

Done (layout, spacing, alignment only): consistent 12 px outer
padding; status rows at even 28 px; buttons equal size in a 2x2 grid
with 3 px gaps; log box with a clear Fixed3D border and a 150 px
minimum height; secondary links as small text links under the log, not
competing buttons; note centred; GitHub mark + link centred at the
very bottom; fixed window 660×560, no whole-window scrolling, nothing
moves after open.
NOT done (performance/stability): no custom colours beyond system
colours (`SystemColors.GrayText` for the note only), no gradients, no
animations, no images, no external UI libraries, no custom drawing
except the 16 px GitHub mark, no extra controls, no extra timers. Good
looks come from alignment and spacing, not effects — a fancier window
would cost startup time and repaint work every 5 s for zero function.

### Verification (Linux, 2026-12-10)

- `dotnet build` **0 errors, 0 warnings**; **97/97 unit tests pass**
  via the reflection runner (81 baseline − 1 removed 0.3.0 presenter
  test + 17 new: 5 status lines, 7 diagnose verdicts, 3 log buffer,
  4 single-file install, 1 no-"已刷新。" guard; `dotnet test` still
  does not work in this VM — canonical run must still happen on
  Windows).
- All three publishes succeed. Shipped `DnsFixGui.exe` verified as a
  GUI-subsystem PE32+ with `requireAdministrator` embedded (2 hits);
  `DnsFix.exe` verified as a console PE32+. Binary string check
  (UTF-16LE): all 0.4.0 labels, status names, note and RepoUrl present;
  "已刷新", "安装 / 授权", "修复一次" absent. Main zip lists exactly
  the two single exes + the minimal script; backup zip lists the one
  exe + 5 native DLLs.
- CLI smoke-tested from a framework-dependent publish on Linux
  (`detect` exit 0, `status` exit 0, help shows 0.4.0). A single-file
  exe cannot run on Linux by design.
- **Never run on Windows:** the 0.4.0 window itself, the 4 buttons,
  the single-file install from the GUI button, the service under the
  single-file install, the GitHub link click — li's next test is the
  first Windows run of all of them. The service binary and reconcile
  logic are unchanged from verified 0.2.3, which is the part that
  carries the most risk and the part that did NOT change.

## 0.3.0 — graphical exe (2026-12-10)

li's decision, 11:38: **no PR** ("this is a Windows thing, they will
know") — the PR draft (`PR-DRAFT.md`) is cancelled and deleted from the
repo; nothing is submitted to GitHub. The project is complete when the
zip is a finished product: download, unzip into the v2rayN folder,
double-click the exe, use the buttons. Normal use is ALL in the GUI —
no PowerShell commands for install/uninstall. Verified core is unchanged
(CLI + service from 0.2.3, whose service auto-add/remove li verified
11:35–11:36); the GUI is a thin shell over the same Engine methods.

### GUI implementation choice (compatibility / performance / stability first, beauty explicitly NOT a requirement)

**WinForms (`System.Windows.Forms`), .NET 8, framework-dependent.**
- Compatibility: WinForms ships inside the `Microsoft.WindowsDesktop.App`
  runtime li already has (his `dotnet --list-runtimes` shows 8.0.22) —
  no extra library, no extra download, nothing to install. WPF would
  also ship in that runtime, but its XAML + retained-mode rendering
  costs more startup time and memory for a window that is 6 buttons and
  a status line, and buys nothing here. Avalonia would add ~10+ MB of
  its own assemblies and a second rendering stack for cross-platform
  benefit this Windows-only tool does not need.
- Performance: plain system controls, system font (Microsoft YaHei is
  the stock Chinese Windows UI font — no external font), no custom
  styling, no animations, no gradients, no external UI libraries. The
  window opens fast and uses almost no CPU when idle (see idle-cost
  table below).
- Stability: WinForms is the oldest, most battle-tested .NET desktop
  stack on Windows; its service interaction is the same `sc.exe` /
  WMI calls the CLI already uses (no new Windows API surface). Two
  exes, not one: `DnsFix.exe` (CLI, console, unchanged) + `DnsFixGui.exe`
  (WinExe, GUI subsystem — verified `PE32+ executable (GUI)`). A single
  exe would have forced a choice between a console window flashing
  behind the GUI and losing CLI output in PowerShell; two exes keep both
  correct. The GUI never shells out to the CLI exe and never spawns
  PowerShell — it calls `Engine` / `GuiServiceControl` in-process.
- Elevation: `DnsFixGui.exe` carries an app.manifest with
  `requireAdministrator` (verified embedded in the shipped exe), so
  double-click shows the UAC prompt. If the user declines, the app does
  not start at all (no half-working window). The form still guards
  `IsAdmin` on load in case the manifest is bypassed.

### Buttons (exact mapping; every label is plain Chinese, no command names)

| Button | What it does |
|---|---|
| 安装 / 授权 | Service not installed: install the service (whole-folder copy, 0.2.3 logic) + run Fix once (Smart, no --force). Service installed: the label becomes “修复一次” and it just runs Fix once. If the rule is already there, it says so and writes nothing (avoids racing the service's own reconcile). |
| 暂停 + 紧急恢复 | Stop the service, show a preview of ONLY our rules (count + servers), and delete them only after the user clicks Yes. Never a wildcard delete. |
| 恢复服务 | Start the service if it is installed but stopped; says so if it is already running or not installed yet. |
| 卸载服务 | Stop service → remove ONLY our rule → delete service → delete the Program Files folder (0.2.3 logic; aborts the service delete if our rule cannot be removed, so no orphan rule). |
| 查看日志 | Shows the last 50 lines of `%ProgramData%\v2rayN-DNS-Fix\diagnostic.log` in a window (no Notepad dependency). |
| 刷新 | Re-run DetectAsync (full, with DNS timings) and update the whole window. |

**Refresh decision (li let us choose): Refresh stays re-detect.** It is
the most useful function: the window goes stale the moment TUN is
toggled or the network changes, and re-detect is the only way to show
the true current state. The "fix once" function already exists as the
second state of the 安装 / 授权 button, so no button is wasted. The
5 s timer and network-event handler use a LIGHT refresh instead
(scan + NRPT list, no DNS timings — see below).

**Required element — bottom note in the window itself:** the last line
of the window reads: “不用了？先点“卸载服务”，再把解压出来的文件夹删掉，就是干净卸载，什么都不会留下。” Uninstall really does that
(stop service, remove only our rule, delete service + Program Files
folder), so deleting the unzipped folder afterwards leaves nothing
except the ProgramData state/log folder, which the window's log view
reads from (kept deliberately, for inspection).

### Final review (0.3.0) — long-term use, low performance, stability

Long-term (service runs for weeks/months):
- **NRPT rule is never re-created on a tick.** 0.3.0 adds an
  early-return in `Engine.FixAsync`: if our rule is already there with
  exactly the servers the scan found, it returns "Already applied"
  before probing or diagnosing. Found in review: before this, every
  service reconcile (every 5 s) re-ran the probe + the full Smart
  diagnosis (up to ~60 s when the stall reproduces) even though
  nothing had changed. New test `Fix_RuleAlreadyApplied_…` proves it.
- **Log does not grow without limit.** `StateStore.AppendLog` rotates
  at 512 KiB (moves to `diagnostic.old.log`, overwrite) — verified by
  reading the code; total log footprint is bounded at ~1 MiB. Found in
  review: the Worker logged one line per reconcile (~17,000 lines/day),
  which would have churned the rotation every few hours. 0.3.0 logs a
  reconcile outcome only when it CHANGES; steady state is silent.
- **State file does not grow:** `state.json` is rewritten only on
  fix/unfix/diagnosis, one small JSON object, atomic write.
- **No diagnosis on any timer.** Diagnosis runs only on 安装 / 授权
  (or 修复一次) and on the service's own reconcile when the rule is
  absent. The GUI 5 s timer and network-event handler use light
  refresh only (new `DetectAsync(..., includeTimings: false)`; test
  `Detect_LightRefresh_HasNoTimings` proves no timings are produced).
- **Worker loop:** event-driven (`SubscribeInterfaceChange`) + 5 s
  fallback wait; when nothing changed it does one Scan + one cheap
  FixAsync early-return per wake (WMI process query + NRPT list +
  config reads, milliseconds). No work accumulates: no timer creates
  tasks, the wake event is reset each loop, the subscription is
  disposed on stop.

Idle cost (honest): **not measured on Windows** — the GUI window has
never run on Windows, and idle CPU/memory were not measured on Linux
either (a Windows GUI cannot run here). What is measured: the
framework-dependent publish is 3.3 MB; the GUI adds ~200 KB of its own
DLLs over the CLI. What is true by construction: GUI closed = service
only (one Scan + one early-return FixAsync per 5 s wake, no diagnosis,
no log line when steady); GUI open = one window, one 5 s light refresh
(scan + NRPT list, no timings), no background diagnosis, no PowerShell
spawning, no WMI query in a tight loop. Expected idle cost is a few
tens of MB for the WinForms process (the .NET runtime + WinForms) and
~0% CPU between refreshes; li's Windows run is the measurement that
counts, and the log view shows whether the service is churning.

Stability — every long-running failure path, and what the code does:
- v2rayN closed: Scan verdict WAIT → `RecoverStaleRule` removes our
  rule (service) / GUI shows "等待". Reopened: next reconcile runs
  FixAsync and re-adds after diagnosis reproduces (same Smart gate as
  manual `fix`; if the cache hides the stall it waits for a slow sample
  — same behaviour as 0.2.2, documented, not a new failure).
- TUN toggled rapidly: single-threaded Worker loop serialises
  reconciles; GUI "修复一次" skips when the rule is already present;
  residual race (GUI fix + service fix both Adding at the same instant
  when the rule is absent) can create a second own rule — both carry
  the same InstallId, so 暂停 + 紧急恢复 removes both, and state
  records the last GUID. Documented as a known residual, not hidden.
- Network disconnected/reconnected: interface-change event wakes the
  Worker; Scan fails → rule cleaned up; reconnect → re-added.
- Machine sleep/wake: same interface event on wake; service also
  reconciles on its 5 s fallback, so a missed event cannot leave a
  stale rule for long.
- Service restarted: start recovery (`RecoverStaleRule`) removes a
  stale own rule when TUN is not running; otherwise the loop re-adds.
- ProgramData state lost (state.json/owner.txt deleted): `UnfixAsync`
  reports nothing to remove; 暂停 + 紧急恢复 reports no install
  record and deletes nothing (never guesses); a rule left behind in
  that state is visible in 查看日志 / `Get-DnsClientNrptRule` and must
  be removed by hand — the GUI refuses to delete a rule it cannot
  prove is ours. Documented, not claimed handled.
- NRPT rule deleted by hand: next reconcile sees the recorded GUID
  absent from the list and re-creates it (after diagnosis); no crash.
- Foreign NRPT rule present: `FindConflicts` → fix refuses with the
  conflict named; GUI shows it in the detail box.
- Domain-joined / GPO present: policy check throws → fix refuses,
  detect records a conflict; GUI shows it.
- GUI operation fails (any button): the exception is caught, the
  status line shows the reason in plain Chinese, buttons are
  re-enabled, the window never crashes, no half-written rule (dirty
  flag + post-write verification in `FixAsync` are unchanged).

Re-read pass (same bug classes as 0.2.0/0.2.1/0.2.3 — wrong API call,
single-file copy, wrong folder, swallowed error, misleading success):
- Checked: `ServiceInstaller.Install` from the GUI uses
  `AppContext.BaseDirectory` (the publish folder, not the working
  directory) and its RequiredFiles list includes `DnsFix.exe` — the
  combined publish contains both exes, so install from the GUI folder
  works; a folder with only the GUI exe refuses with the missing files
  named.
- Checked: `GuiServiceControl.UninstallAsync` mirrors the CLI abort
  rule (own rule unremovable → service NOT deleted).
- Checked: `PauseAndRecover` re-reads each rule by GUID immediately
  before deleting and stops on ownership change mid-way.
- Checked: MainForm `BeginInvoke` callback — `RefreshAsync` catches
  its own errors, so the async-void callback cannot crash the window.
- Checked: no button label uses a command name; no GUID in the main
  view; diagnosis threshold/samples unchanged (3,000 ms, 2 samples,
  antigravity.google. first).
- Found and fixed in this pass (see above): FixAsync re-diagnosing
  every 5 s; Worker logging every 5 s; GUI timer re-running full
  timings. No other code changes were needed in the re-read.

Verified on Linux 2026-12-10: `dotnet build` **0 errors, 0 warnings**;
**81/81 unit tests pass** via the reflection runner (66 baseline + 15
new: 6 GuiPresenter, 7 GuiServiceControl, 1 light-refresh, 1
early-return). Both publishes succeed (framework-dependent 3.3 MB,
self-contained 163 MB — the jump from 74 MB is the WindowsDesktop
runtime that WinForms ships in; backup only). Framework-dependent DLL
smoke-tested from a COPIED publish folder (`dotnet DnsFix.dll detect`,
exit 0); shipped `DnsFixGui.exe` verified as a GUI-subsystem PE32+
with `requireAdministrator` embedded, and its DLL contains the
bottom-note and button strings. **Never run on Windows:** the GUI
window itself, `install` from the GUI button, and the service
auto-reconcile under the new early-return — li's next test is the
first Windows run of all three.


## 0.2.3 — service install 1053 fix (2026-12-10, same day as 0.2.2)

What li verified with 0.2.2 on his real Windows 11 machine (11:22):
plain `fix` (no `--force`) reproduced the stall itself (diagnosis
A_AAAA P50 5 ms / P95 11,271 ms / timeout-rate 50%) and wrote rule
`{34EDDB5D-0AB0-4AC6-BA8B-30BAF5702913}` → 1.1.1.1,8.8.8.8; his
antigravity script then measured A_AAAA default 2 ms / AAAA 1 ms. The
0.2.2 section below still says plain `fix` was "never run on Windows" —
that is now out of date; plain `fix` is verified, the service install is
what is not.

What li then ran (11:25, admin, 0.2.2 framework-dependent):
`.\DnsFix.exe install --v2rayn-dir "D:\v2aryN\v2rayN-windows-64-desktop\v2rayN-windows-64"`
→ `Installed to C:\Program Files\v2rayN-DNS-Fix\DnsFix.exe (InstallId
f26ffcc5-a07d-44a0-b5b8-c90acf88027b). Registering service…`
→ `ERROR: Service created but start failed: [SC] StartService failed
1053: service did not respond to start or control request in timely
fashion.` (The bare `install` before that had already failed with
"v2rayN.exe not found in '...publish-win-x64'" — see fix 2 below.) He
then uninstalled the broken service with 0.2.2's `uninstall`; the
Program Files folder with the lone DnsFix.exe was left behind (0.2.2's
uninstall did not delete it).

Root cause (confirmed by reading `Program.cs Install()`, not guessed):
it did `File.Copy(exe, installed)` — ONE file. The publish is NOT
single-file: DnsFix.exe is a 151,552 B apphost that needs DnsFix.dll,
DnsFix.Core.dll, DnsFix.runtimeconfig.json, DnsFix.deps.json and ~200
dependency DLLs beside it (framework-dependent folder 3.1 MB / 40 files;
self-contained 74 MB / 222 files). The lone exe in Program Files could
not load its assemblies or runtimeconfig, the .NET host never started,
and SCM reported 1053 after its ~30 s start timeout. This was never
caught because install had never run on Windows before, and the Linux
smoke test ran `dotnet DnsFix.dll detect` from inside the publish
folder — where all the files were present.

Fixes (all in 0.2.3):
1. **Install copies the whole publish folder** (`ServiceInstaller`,
   new in `DnsFix.Core`, unit-tested). It verifies the required files
   (`DnsFix.exe`, `DnsFix.dll`, `DnsFix.Core.dll`,
   `DnsFix.runtimeconfig.json`, `DnsFix.deps.json`) in the source
   publish folder AND in the destination before `sc.exe create` is ever
   called; a missing runtimeconfig aborts the install with the missing
   files named, and no broken service is registered. All files are
   copied recursively (the publish is flat today, but a future publish
   subfolder would otherwise be silently dropped).
2. **Install finds v2rayN the way detect/fix do** (`ResolveV2rayNRoot`:
   `--v2rayn-dir` flag, stored root, running `v2rayN.exe` process,
   own directory — each accepted only if `v2rayN.exe` really exists
   there). Running `install` from a publish subfolder no longer errors
   while v2rayN is running.
3. **Worker yields before doing any work** (`Worker.ExecuteAsync` now
   starts with `await Task.Yield()`, plus a try/catch around the start
   recovery). Second 1053 cause, checked against the hosting docs: on
   .NET 8, `BackgroundService.StartAsync` runs `ExecuteAsync`
   synchronously until its first real await, so the synchronous prefix
   (`RecoverStaleRule` → full Scan: WMI query + CIM NRPT listing +
   config reads, then another Scan before the first await in the loop)
   delayed the host reporting Started to the SCM. The 30-60 s Smart
   diagnosis in the loop cannot block start (it runs after the first
   await), but the synchronous prefix could. `Task.Yield()` is the
   documented pre-.NET 10 workaround; .NET 10 runs the whole
   `ExecuteAsync` on a background thread, but this binary targets .NET 8.
   The missing-DLLs cause above is the primary one on li's machine (the
   host could not start at all); this is defence against the second.
4. **Uninstall now deletes the Program Files folder too**
   (`ServiceInstaller.RemoveInstallDirectory`), but only when the folder
   holds nothing foreign (no `v2rayN.exe`, no other `.exe` than
   `DnsFix.exe`, no subdirectories). A refusal is a warning, never a
   failed uninstall. It also no longer fails on `sc delete` when the
   service is already gone — there is still a folder to clean up.
   Install reuses an existing directory only under the same
   nothing-foreign check, which is exactly li's current state (0.2.2
   left `C:\Program Files\v2rayN-DNS-Fix\` with a lone DnsFix.exe after
   he uninstalled the service); a foreign directory still refuses with
   "inspect it manually".

Verified on Linux 2026-12-10: `dotnet build` **0 errors, 0 warnings**
(one CA1416 warning on the first 0.2.3 build — calling the Windows-only
`CreateProtectedDirectory` from the multi-targeted Core — fixed with the
documented `OperatingSystem.IsWindows()` guard, not a suppression);
**66/66 unit tests pass** via the reflection runner (60 baseline + 6 new
`ServiceInstallerTests`: whole-folder copy, missing-runtimeconfig
refusal with no service registered, v2rayN found via running process,
null when nothing found, folder delete / foreign-content refusal,
reuse of the broken-0.2.2 lone-exe directory). Both publishes succeed
(framework-dependent 3.1 MB, self-contained 74 MB); framework-dependent
DLL smoke-tested from a COPIED publish folder on Linux
(`dotnet DnsFix.dll detect` from `/tmp/sim-install`, exit 0) — the
exact scenario that failed on Windows with the single-exe copy.
**Still never run on Windows:** `install` registering + starting the
service, and the service auto-adding/removing the rule on TUN on/off —
that is exactly what li must now test.

## 0.2.2 — Smart diagnosis now probes antigravity.google. first (2026-12-10, same day as 0.2.1)

What li verified on his real Windows 11 machine with 0.2.1 (11:04):
`fix --force` wrote NRPT rule `{83BC1565-A861-4F53-878F-97CB92D2AFF9}` →
`1.1.1.1,8.8.8.8`, verified in effective policy; his antigravity script
went from A_AAAA default **11,095 ms** / AAAA **11,045 ms** to **2 ms** /
**1 ms**. The 11 s stall is fixed by the NRPT rule — but plain `fix`
refused to write it, because Smart diagnosis probed
`accounts.google.com` / `chatgpt.com`, which are cache-fast on his
machine (0-16 ms) and said NOT REPRODUCED while antigravity was 11 s
slow. li decreed: **antigravity.google. is the standard test domain
from now on** — and chose "fix diagnosis first" as the next step.

Change (one list, one place — `Settings.EffectiveDiagnoseDomains` in
`src/DnsFix.Core/Models.cs`, read by both `Engine.DetectAsync` timings
and `SystemDiagnosis.DiagnoseAsync`, so detect now shows antigravity
timings too):
- Default list is now exactly two domains:
  `["antigravity.google.", "accounts.google.com"]`.
  antigravity first, trailing dot exactly as in li's script.
- `chatgpt.com` is dropped: it measured 0 ms every time on li's
  machine — pure cache noise, no diagnostic value.
- The one secondary domain kept is `accounts.google.com`: it also
  showed the stall in Issue #10439 (A_AAAA 10,828 ms) and li measured
  it cold at 435 ms once, so it is a real second signal, not noise.

Gate (unchanged in kind, now testable — `SystemDiagnosis.SlowSamples` /
`IsReproduced`, the exact predicate `DiagnoseAsync` runs):
- Threshold stays **3,000 ms** (`Settings.SlowThresholdMs`, default);
  samples stay **2 per domain per query kind** (A / AAAA / A_AAAA
  probed separately). A normal cold-cache first lookup is 150-200 ms
  (435 ms worst seen) — far below 3,000 ms, so ordinary cold lookups
  can never trigger the gate; only the genuine 11 s pattern can.
- "A" alone never counts: A is 1-2 ms even while AAAA stalls.
- New tests prove the gate on li's real numbers: antigravity A_AAAA
  11,095 ms + AAAA 11,045 ms with accounts fast → REPRODUCED;
  accounts/chatgpt fast alone → NOT reproduced; all samples ≤ 435 ms
  (cold cache) → NOT reproduced; slow A alone → NOT reproduced.

Cache honesty: `SystemDiagnosis` does **not** clear the Windows DNS
cache, and 0.2.2 does not add a cache-clear. Each domain/kind is
sampled twice and the verdict uses the worst sample, so one cold 11 s
stall is caught even if the second sample is warm — but if the name was
JUST resolved (browser just opened antigravity, or a previous `fix`
run), both samples can be cache-fast and Smart will still say NOT
REPRODUCED. That is a known false negative, not a gate bug. Workaround
for li: run `Clear-DnsClientCache` in PowerShell just before `fix`,
or use `--force` — justified when his own antigravity script already
reproduced the 11 s stall. No cache-clear was added because flushing
the system resolver cache from inside the tool would be a behaviour
change beyond this diagnosis-domain fix, and the manual workaround
already exists.

Also in 0.2.2 (carried over from the partial work found in the tree):
`detect` now prints the actual CIM failure text via
`IWindowsSystem.LastNrptListError` when the registry fallback is used,
instead of only "CIM PS_DnsClientNrptRule.Get failed". The CIM Get call
itself is unchanged — on li's machine it still fails and the registry
fallback still supplies the listing, while CIM Add writes fine (proven
by the 11:04 `fix --force`). Why Get fails while Add works is still
unknown; it is surfaced, not hidden.

Verified on Linux 2026-12-10: `dotnet build` 0 errors, 0 warnings;
**60/60 unit tests pass** via the reflection runner (55 baseline +
5 new Smart-gate tests; `dotnet test` still does not work in this VM —
canonical run must still happen on Windows). Both publishes succeed:
framework-dependent 3.1 MB, self-contained 74 MB; framework-dependent
DLL smoke-tested on Linux (`dotnet DnsFix.dll detect`, exit 0).
**Still never run on Windows:** plain `fix` (no `--force`) reproducing
via antigravity and writing the rule — that is exactly what li must
now test.

## 0.2.1 — `detect` "无效查询" fix (2026-12-10, same day as 0.2.0)

On li's real Windows 11 machine, v0.2.0 `detect` died immediately with
`ERROR: 无效查询` and no scan result. Root cause, confirmed by reading the
code (not guessed): `ListNrptRules()` ran WQL
`SELECT Name,DisplayName,Namespace,NameServers,Comment FROM PS_DnsClientNrptRule`
in `Root\Microsoft\Windows\Dns`. `PS_DnsClientNrptRule` is a CDXML provider
class (`dynamic`, provider `DnsClientPSProvider`) with **no enumerable
instances** — it exposes only the four static methods Add/Get/Remove/Set.
A WQL enumeration of it is an invalid query, and Windows answers exactly
with ManagementException "无效查询". `Program.cs` then printed only
`ex.Message`, so the failing call was invisible. Every other WMI query in
the codebase was checked: `Win32_Process`, `Win32_ComputerSystem` and
`Win32_Service` in `root\CIMV2` are regular WMI classes where WQL SELECT is
valid, and all three call sites already catch ManagementException — no
change needed there. `VerifyOwnRulePresent` never queried
`PS_DnsClientNrptPolicy` (no such query exists in the code); it re-reads
our rule by GUID, which is what the fixed `GetNrptRuleByGuid` now does.

Fix (Microsoft Learn, "Get method of the PS_DnsClientNrptRule class",
`https://learn.microsoft.com/en-us/previous-versions/windows/desktop/dnsclientpsprov/get-ps-dnsclientnrptrule`):
`uint32 Get([in] string GpoName, [in] string Name[], [in] string Server,
[out] DnsClientNrptRule cmdletOutput[]);` — Name is a string array per the
MOF; omitting it lists all rules. `ListNrptRules()` now calls the static
`Get` via `ManagementClass.InvokeMethod` (Name left unset; one retry with
an explicitly empty `string[]` if the provider rejects an unset Name),
checks `ReturnValue != 0`, and parses `cmdletOutput` (null / single
`ManagementBaseObject` / array) via the new pure, testable
`NrptParsing` helpers. `GetNrptRuleByGuid()` now calls `Get` with
`Name = new[] { guid }`, falling back to list-all + local filter if the
provider rejects the Name filter. Writes are unchanged: CIM Add/Remove only.

Resilience (the part that would have saved the 0.2.0 test round):
`Engine.DetectAsync` now catches a ListNrptRules failure, keeps the scan
result, and writes the failing call into the snapshot notes
("NRPT list unavailable — PS_DnsClientNrptRule.Get (Root\Microsoft\Windows\
Dns) failed: …"); `FixAsync` refuses to write with the call named instead
of crashing; `Program.cs` now prints the inner exception too. A read-only
registry fallback was added for listing only (HKLM\SYSTEM\CurrentControlSet\
Services\Dnscache\Parameters\DnsPolicyConfig + HKLM\SOFTWARE\Policies\
Microsoft\Windows NT\DNSClient\DnsPolicyConfig; Name = REG_MULTI_SZ,
GenericDNSServers = REG_SZ semicolon-delimited, MS-GPNRPT §2.2.2), used
only if CIM Get fails, flagged in detect notes via
`NrptListUsedRegistryFallback`. Writes never use the registry.

Verified on Linux 2026-12-10: `dotnet build` 0 errors, 0 warnings;
`dotnet publish -r win-x64 --self-contained` succeeded (PE32+ exe);
43/43 unit tests pass via the reflection runner (32 old + 11 new:
cmdletOutput/registry parsing, detect surviving a ListNrptRules failure).
`dotnet test` still does not work in this VM (testhost never connects) —
canonical run must still happen on Windows. The CIM Get call itself,
the Get-by-Name call, and the registry fallback have **never run on
Windows**: that is exactly what li must now test — does `detect` run
without "无效查询", does it list his (empty) NRPT rules, and does `fix`
proceed past detect.

## Why is the package 73–74 MB? (li's question, 2026-12-10)

Short answer: **DnsFix.exe itself is only ~148 KB. The 74 MB is the
self-contained .NET 8 runtime + framework libraries bundled inside the
folder so the program runs on a machine with no .NET installed at all.**
The C++ 0.1.0-alpha zip was 66 KB because it was **source-only — it
contained no compiled EXE at all** (and was never built or Windows-tested),
so the size comparison is not like-for-like. A compiled C++ EXE would
indeed be small (a few hundred KB), but that program does not exist yet;
comparing our 74 MB folder with their 66 KB of source compares a finished
binary with an unbuilt sketch.

Measured 2026-12-10 (both from the same build):

| Publish | Folder | DnsFix.exe | DnsFix.dll | Needs on the PC | Package |
|---|---|---|---|---|---|
| **Framework-dependent — MAIN / default** (`publish-win-x64-framework-dependent/` on disk; `publish-win-x64/` inside the main zip) | 3.1 MB | 151,552 B | 22,016 B | **.NET 8 Desktop Runtime** (Microsoft official download, one-time install). Check with `dotnet --version` → expect `8.x.x`. | `v2rayN-DNS-Fix-0.2.3-alpha.zip` (main) |
| Self-contained — backup only (`publish-win-x64/` on disk; `publish-win-x64-self-contained/` inside its zip) | 74 MB | 151,552 B | 22,016 B | Nothing. Runtime is inside the folder. | `v2rayN-DNS-Fix-0.2.3-alpha-self-contained.zip` (backup, only if no .NET 8 and none will be installed) |
| Minimal script (`scripts/DnsFix-Minimal.ps1`) | 5,129 B (104 lines) | — | — | Nothing (plain PowerShell 5.1, manual run) | included in the main zip |

Verified on this Linux VM 2026-12-10: the framework-dependent DLL runs
(`dotnet DnsFix.dll detect` prints a proper snapshot, exit 0; `--help`
works). The self-contained DLL cannot be launched the same way here —
`dotnet publish-win-x64/DnsFix.dll detect` fails with "libhostpolicy.so
not found / Failed to run as a self-contained app", which is expected:
a self-contained publish has no framework reference in its
runtimeconfig and its EXE is a Windows PE. Its managed code is identical
to the framework-dependent one (same DnsFix.dll, 22,016 B, same build),
and the shared Core logic is covered by the 60 unit tests below (0.2.2).

Default, per li 2026-12-10: a normal machine is assumed to have (or to
be able to install) the .NET 8 Desktop Runtime, so the small
framework-dependent build is the main package and the 74 MB
self-contained build is backup only. **The language decision does not
change on size alone**: a C++ rewrite would save ~70 MB of disk, but
would throw away the tested C# codebase, the NRPT/ownership logic and
the audit below, for a saving that costs li nothing at runtime (the
program idles; it does not download 74 MB on every run). If disk size
ever becomes the deciding factor, say so and the C++ port can be
revisited on its merits.

## 0.2.1 full Windows-call audit (expanded scope, 2026-12-10)

Every Windows-only call was checked against its official source before
0.2.1 was packaged. "Pass" = verified against the cited source;
"UNVERIFIED" = cannot be proven from this VM, with the exact Windows
test li must run.

| # | Call | Official source | What was verified | Result |
|---|---|---|---|---|
| 1 | `PS_DnsClientNrptRule.Get` — `Get(GpoName, Name[], Server, out cmdletOutput[])` | https://learn.microsoft.com/en-us/previous-versions/windows/desktop/dnsclientpsprov/get-ps-dnsclientnrptrule | Name is `string[]`, cmdletOutput is `DnsClientNrptRule[]`; list-all = Name unset; ReturnValue 0 = success. Code calls it via `ManagementClass.InvokeMethod("Get")`, parses null/single/array. | Pass (call shape); runtime behaviour UNVERIFIED — li: `detect` must run without "无效查询" |
| 2 | `PS_DnsClientNrptRule.Add` — `NameServers[]`, `Namespace[]`, `NameEncoding`, `Comment`, `DisplayName`, `PassThru`, `cmdletOutput` (single object) | https://learn.microsoft.com/en-us/previous-versions/windows/desktop/dnsclientpsprov/add-ps-dnsclientnrptrule | NameServers/Namespace are `string[]` (code passes arrays); NameEncoding optional, not set (provider default); Comment/DisplayName `string`; cmdletOutput single object — **bug found**: System.Management may surface it as a one-element array, old code threw "Add succeeded but returned no rule object" after Add had succeeded. Fixed to parse both shapes. | Pass (fixed); runtime UNVERIFIED — li: `fix` must create the rule |
| 3 | `PS_DnsClientNrptRule.Remove` — `Name` (string, required), `Force`, `PassThru` | https://learn.microsoft.com/en-us/previous-versions/windows/desktop/dnsclientpsprov/remove-ps-dnsclientnrptrule | Name is `string` not `string[]` (code passes the exact Name read back); Force/PassThru booleans. | Pass (call shape); runtime UNVERIFIED — li: `unfix` must remove only our rule |
| 4 | `PS_DnsClientNrptRule.Set` | https://learn.microsoft.com/en-us/powershell/module/dnsclient/set-dnsclientnrptrule?view=winserver2012r2-ps | Not used anywhere in the code (grep: no `Set` call). Updates are delete + recreate, by design. | N/A |
| 5 | `PS_DnsClientNrptPolicy.Get(Effective, Namespace, out cmdletOutput[])` | https://learn.microsoft.com/powershell/module/dnsclient/get-dnsclientnrptpolicy | `Effective` bool, `Namespace` string, cmdletOutput `DnsClientPolicyConfiguration[]`. **Not used**: "effective policy" verification in the code is a re-read of our rule by GUID, not a NrptPolicy call — BUILD.md now says so honestly. | N/A (not used; no WQL against it exists) |
| 6 | WQL `Win32_Process` — ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine, CreationDate; `OR` filter | https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-process | All six fields exist with the types the code assumes (uint32/string/datetime); `searcher.Get()` enumeration is valid (regular WMI class, unlike the CDXML NRPT class). Names in the filter are constants from code, no injection. | Pass |
| 7 | WQL `Win32_ComputerSystem.PartOfDomain` | https://powershell.one/wmi/root/cimv2/win32_computersystem | PartOfDomain is boolean; class has exactly one instance. **Bug found**: old code swallowed failures and returned false ("not domain-joined"), silently clearing the policy gate. Now throws a named error; detect records a conflict, fix refuses. | Pass (fixed); runtime UNVERIFIED |
| 8 | WQL `Win32_Service` — Name, PathName; `WHERE Name='V2rayNDnsFix'` | https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-service | Name is the Key (string), PathName is the binary path (string); enumeration valid. Failure returns false/null (fail-safe directions: install proceeds to `sc create` which surfaces "already exists"; emergency-recover only deletes own rules). | Pass |
| 9 | `GetBestInterface(IPAddr DWORD, PDWORD)` / `GetBestInterfaceEx(struct sockaddr*, PDWORD)`; SOCKADDR_IN6 28 B (family 0, port 2, flowinfo 4, addr @8, scope @24); AF_INET6 = 23 | https://learn.microsoft.com/en-us/windows/win32/winsock/ipv6-support-2 (sockaddr_in6 layout); https://sourceforge.net/p/mingw-w64/mingw-w64/ci/0818d25b01b313ed4926334e5e058d7dacbc09b0/tree/mingw-w64-headers/include/iphlpapi.h (both signatures); https://learn.microsoft.com/en-sg/dotnet/api/system.net.sockets.addressfamily?view=net-7.0 (InterNetworkV6 = 23) | P/Invoke declarations match the C signatures (uint + out uint; byte[] marshals as `sockaddr*`); IPv4 DWORD built in network byte order; IPv6 buffer 28 bytes with 23 at byte[0], address at offset 8. | Pass (declarations); runtime UNVERIFIED — li: `detect` route check must accept the TUN DNS |
| 10 | `NotifyIpInterfaceChange(ADDRESS_FAMILY, callback, context, BOOLEAN, HANDLE*)` / `CancelMibChangeNotify2(HANDLE)` | https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-notifyipinterfacechange | AF_UNSPEC = 0 (code passes 0); Family is USHORT (code: ushort); callback `(PVOID, PMIB_IPINTERFACE_ROW, MIB_NOTIFICATION_TYPE)` matches delegate `(IntPtr, IntPtr, int)`; deregister via CancelMibChangeNotify2, never from the callback thread. **Minor fix**: removed a no-op `GC.KeepAlive` in the subscription constructor — the stored delegate field is the real lifetime guarantee. | Pass (declarations); runtime UNVERIFIED — li: service must wake on network change |
| 11 | `sc.exe create` / `sc.exe failure` — `binPath=` / `start=` / `DisplayName=` / `reset=` / `actions=` | https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-server-2012-r2-and-2012/cc990289(v=ws.11) (create); https://technet.microsoft.com/en-us/library/cc742019(v=ws.11).aspx (failure) | **Bug found (second copy of the same class)**: both pages state "A space is required between an option and its value… If the space is omitted the operation will fail." Code passed `binPath=...`, `start=auto`, `DisplayName=...`, `reset=86400`, `actions=...` as single tokens — `install` and recovery setup would have failed on Windows. Fixed: option and value are separate ArgumentList entries. `sc stop/start/delete` take only the service name — correct as-is. | Pass (fixed); runtime UNVERIFIED — li: `install` must register + start the service |
| 12 | Registry NRPT storage — local `HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig\{GUID}`, GPO `HKLM\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig\{GUID}`; `Name` REG_MULTI_SZ, `GenericDNSServers` REG_SZ semicolon-delimited | https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpnrpt/06088ca3-4cf1-48fa-8837-ca8d853ee1e8 (§2.2.2.13); https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-gpnrpt/0fb6a915-3dcc-439b-bace-674100c97a25 (Name REG_MULTI_SZ example) | Both key paths, value names and types match; fallback is read-only (listing only, writes stay CIM Add/Remove). Note: `DisplayName`/`Comment` are CIM-only, not MS-GPNRPT values — the fallback reads them opportunistically and tolerates null. | Pass (format); runtime UNVERIFIED — li: only matters if CIM Get fails |
| 13 | `System.Management` — `ManagementClass(string scope, string className, ObjectGetOptions)`, `ManagementObjectSearcher(string scope, string query)` | https://learn.microsoft.com/en-us/dotnet/api/system.management.managementobjectsearcher?view=net-11.0-pp (searcher ctors incl. (String, String)); ManagementClass overload proven by `dotnet build` 0 errors against System.Management 8.0.0 | Scope strings are namespaces (`root\Microsoft\Windows\Dns`, `root\CIMV2`), class names are class names — never swapped. **Minor fix**: `GetMethodParameters` / `InvokeMethod` null results now throw a named error instead of a bare NullReferenceException. | Pass |
| 14 | Error handling — no bare catch returning a misleading success | Code audit (all `catch` sites read) | Every Windows call that throws now surfaces operation name + exact call + message. Remaining deliberate swallows are fail-safe and documented: `GetProcesses` failure → empty → scan WAIT; `RouteMatches` failure → false → candidate rejected; `VerifyOwnRulePresent` failure → false → fix refuses to claim success and cleans up; `CleanupOwnRule` failure → logged, returns false. `Uninstall` no longer deletes the service when the own rule could not be removed (old code orphaned the rule). | Pass (by construction); proven by 6 new fake-based resilience tests |
| 15 | Command coverage (fake-based) | New tests `CommandResilienceTests` + `DetectResilienceTests` | `detect` survives ListNrptRules + policy-check failures (snapshot + named conflict); `fix` refuses (not crashes) on both, with the call named; `unfix`/`RecoverStaleRule` survive listing failure; `status` needs no Windows calls. `install`/`uninstall`/`emergency-recover` are thin Program.cs wrappers over the audited calls — no fake-based test exists for them (they need the real SCM/CIM); marked UNVERIFIED. | Pass for Engine commands; UNVERIFIED for install/uninstall/emergency-recover on Windows |
| 16 | `install` file copy + `BackgroundService` start (0.2.3) | This file, §0.2.3; `ServiceInstaller.cs`; `Worker.cs` | **Bug found**: Install copied only DnsFix.exe (see §0.2.3 root cause). Fixed: whole-folder copy + required-file verification before `sc create`. **Second cause checked**: on .NET 8 `BackgroundService.StartAsync` runs `ExecuteAsync` synchronously to its first await, so the synchronous Scan prefix delayed SCM start reporting; fixed with `await Task.Yield()` first + try/catch on start recovery. `sc.exe create` spacing was already fixed in 0.2.1 (row 11) and is not the 1053 cause — `sc create` succeeded on li's machine, `sc start` failed. | Pass (call shape + fake tests); runtime UNVERIFIED — li: `install` must register + start, service must add/remove the rule on TUN on/off |

Bugs fixed by this audit beyond ListNrptRules: (1) `sc.exe` missing spaces after `=` (would have broken `install`); (2) `CreateNrptRule` rejecting a valid array-shaped `cmdletOutput` after a successful Add; (3) `IsDomainJoined`/`GpoNrptPresent` silently returning false on failure (policy gate bypass); (4) `Uninstall` deleting the service while the own rule could not be removed (orphaned rule); (5) `GetMethodParameters`/`InvokeMethod` null results → bare NullReferenceException; (6) misleading `GC.KeepAlive` in the change-subscription constructor.

## Minimal PowerShell version (0.2.1, new)

`scripts/DnsFix-Minimal.ps1` (104 lines, 5,129 bytes, PowerShell 5.1,
Chinese comments) does only the core li described: check TUN
(`xray_tun`/`singbox_tun` Up + has IP) and `v2rayN.exe` + core running —
otherwise print WAIT and change nothing; add ONE NRPT rule
`Namespace "."` → live adapter DNS (else `1.1.1.1`), DisplayName
`v2rayN-DNS-Fix`, Comment `Owner=v2rayN-DNS-Fix`; `-Unfix` removes ONLY
rules whose Comment contains that tag (never a bulk
`Get | Remove -Force`); `-Status` lists only our rule. No service, no
scheduled task, no background process. Trade-off: tiny and transparent,
but manual (TUN off does not auto-remove the rule), no Smart diagnosis,
no conflict scan beyond a foreign global "." rule, no crash cleanup.
The full C# tool is the automatic version; the script is the manual one.
Verified 2026-12-10: real PowerShell 7.4.6 parser, **0 errors** (576
tokens); safety scan clean (no scheduled task, service, bulk Remove,
download or exec); every `Remove` carries `-Name $r.Name` (single GUID);
cmdlet parameter names checked against Microsoft Learn Add/Get/Remove
pages (same sources as audit rows 1–3). **Not run on Windows either** —
first run must be `-Status` on an admin PowerShell, then the plain run
with TUN on.

## What this is

A headless .NET 8 console program (`DnsFix`) + library (`DnsFix.Core`) + unit
tests (`DnsFix.Tests`). V0.1 = read-only detector (`detect`); V0.2 = NRPT
engine (`fix` / `unfix`); V0.3 shape = `--service` mode (same binary, Windows
Service host) is included so the service can be exercised as soon as the
Windows NRPT path is verified. No WPF/WinForms yet — the status window comes
in V0.4.

## How to build (on Windows)

Prerequisites: .NET 8 SDK (8.0.400+), Windows 10/11 x64. (On this Linux
VM the SDK was installed with the official `dotnet-install.sh` script into
`~/.dotnet`, version 8.0.428 — no system-wide install, nothing else on the
machine was changed.)

```powershell
cd src
dotnet build DnsFix.sln -c Release
# Main build (default): framework-dependent, ~3 MB. Needs .NET 8 Desktop Runtime on the machine.
dotnet publish DnsFix\DnsFix.csproj -c Release -r win-x64 --self-contained false -o .\publish-win-x64
# Backup only: self-contained, ~74 MB, runs with no .NET installed.
dotnet publish DnsFix\DnsFix.csproj -c Release -r win-x64 --self-contained -o .\publish-win-x64-self-contained
```

The framework-dependent folder contains `DnsFix.exe` (~148 KB) + its DLLs
(~3 MB total); the self-contained folder additionally bundles the .NET 8
runtime (~74 MB total). Same program, same code, same tests.

On this Linux VM the same commands were used to cross-compile for
`win-x64` (see "What was actually verified" below). The produced EXE cannot
run on Linux; it is a Windows binary.

## How to use (on li's Windows PC — first run)

Run from an **elevated** PowerShell, in a folder next to `v2rayN.exe`
(the installer only needs to *find* v2rayN there; it never modifies it):

```powershell
# 1. Read-only first. Nothing is changed.
.\DnsFix.exe detect

# 2. Dry run: shows exactly what fix would do, changes nothing.
.\DnsFix.exe fix --dry-run

# 3. Real run (Smart mode is the default: NRPT is only written if the slow
#    A_AAAA is actually reproduced on this machine right now).
.\DnsFix.exe fix

# 4. Check, and undo at any time (removes ONLY our own rule):
.\DnsFix.exe status
.\DnsFix.exe unfix

# 5. Install as a service (copies the exe to Program Files, registers the
#    service; the service reconciles on network events only):
.\DnsFix.exe install
.\DnsFix.exe uninstall
.\DnsFix.exe emergency-recover          # preview only
.\DnsFix.exe emergency-recover --apply  # only after reviewing the preview
```

`fix --force` skips the Smart diagnosis gate (AlwaysSync behaviour).
`fix --mode DetectOnly` never writes a rule.

## End-to-end flow (as built)

```
detect:  scan (GUI + cores + config + adapter + route) → NRPT list/conflicts → quick A_AAAA/AAAA samples
fix:     scan → conflict check (foreign global rule / GPO / domain-joined = STOP)
         → probe each DNS candidate directly (raw UDP, TCP fallback, 2 s)
         → Smart: full diagnosis (A and AAAA separately, 2 domains, 2 samples each,
             cold+warm kept, P50/P95/timeout-rate) — apply only if slow A_AAAA reproduces
         → dirty flag set BEFORE any mutation
         → CIM Add (PS_DnsClientNrptRule.Add) → re-read by returned GUID → verify
             effective policy shows the rule → clear dirty flag, record state
         → any failure: remove our rule, report, do not claim success
unfix:   re-read own rule by GUID → verify ownership → CIM Remove by that GUID only
service: on start, remove a stale own rule if TUN is not running; then reconcile
         on network-interface events (+ 5 s fallback); on stop, remove our rule.
```

## What was actually verified (on this Linux VM, 2026-12-10)

| Item | Result |
|---|---|
| `dotnet build DnsFix.sln -c Release` | **Succeeded, 0 errors, 0 warnings** (after the fixes listed below). Command: `dotnet build DnsFix.sln -c Release` in `src/`. |
| `dotnet test` (32 tests) | **Assertions all pass; the vstest runner itself does not work in this VM.** `dotnet test` / `dotnet vstest` repeatedly failed to connect to the testhost process (90 s, then 300 s timeouts; one run ended in MSBuild MSB4166 after a memory-starved spell). The testhost binary never starts here, so no result was ever produced by vstest. Workaround used: a throwaway console runner that invokes every `[Fact]` method by reflection and reports pass/fail — **all 32 tests passed, 0 failed** (output: `TOTAL passed=32 failed=0`). That proves the test logic, not the vstest plumbing. **Canonical check still required: run `dotnet test` on Windows** and confirm it also prints 32 passed. |
| `dotnet publish -r win-x64 --self-contained` | **Succeeded here.** `publish-win-x64/DnsFix.exe` (151,552 bytes; whole folder 74 MB self-contained). This is a Windows binary; it cannot run on Linux (verified: the loader refuses it with a missing `libhostpolicy.so`, as expected). |
| Smoke run of the shipped Core logic (throwaway net8.0 console, Linux) | **Passed.** Candidate priority (LiveAdapter > Config > Template), sing-box derived DNS `172.18.0.2` / `fdfe:dcba:9876::2`, illegal state transition rejected, stale-adapter → Unknown, InstallId/comment round-trip all correct. This proves the pure logic runs, not the Windows paths. |
| Raw DNS probe to 1.1.1.1 on this VM | **Inconclusive — sandbox artifact.** Outbound UDP is blocked in this VM (`Operation not permitted`, confirmed with Python + `dig`, which also shows DNS answers intercepted locally with REFUSED in 1 ms). The probe correctly fell back to TCP and reported the garbage reply instead of claiming success. The probe code must be re-verified on Windows. |
| Windows compile of the CIM/WMI/P/Invoke code | **Not verified.** The code compiles targeting `net8.0-windows`, but `PS_DnsClientNrptRule.Add/Remove`, `GetBestInterfaceEx`, `NotifyIpInterfaceChange` and the service path have **never run on Windows**. That is the single biggest remaining risk and the first thing to test on li's PC (in a VM snapshot first). |
| 0.2.1 rebuild (2026-12-10) | `dotnet build` **0 errors, 0 warnings**; `dotnet publish -r win-x64 --self-contained` succeeded; **43/43 tests pass** via reflection runner (32 old + 11 new). CIM `Get` / Get-by-Name / registry fallback still **never run on Windows** — li's next `detect` is the test. |
| 0.2.2 rebuild (2026-12-10) | `dotnet build` **0 errors, 0 warnings**; both publishes succeed (framework-dependent 3.1 MB, self-contained 74 MB); **60/60 tests pass** via reflection runner (55 baseline + 5 new Smart-gate tests). Framework-dependent DLL smoke-tested on Linux (`dotnet DnsFix.dll detect`, exit 0). |
| 0.2.3 rebuild (2026-12-10) | `dotnet build` **0 errors, 0 warnings** (one CA1416 fixed with an `OperatingSystem.IsWindows()` guard, not a suppression); both publishes succeed (framework-dependent 3.1 MB, self-contained 74 MB); **66/66 tests pass** via reflection runner (60 baseline + 6 new `ServiceInstallerTests`). Framework-dependent DLL smoke-tested from a COPIED publish folder on Linux (`dotnet DnsFix.dll detect` from `/tmp/sim-install`, exit 0). `install` start + service auto-reconcile **never run on Windows** — li's next test. |
| NRPT write / 11 s fix | **Verified on li's Windows 11 machine with 0.2.1 `fix --force` (2026-12-10 11:04):** rule `{83BC1565-A861-4F53-878F-97CB92D2AFF9}` → 1.1.1.1,8.8.8.8, antigravity A_AAAA 11,095 ms → 2 ms, AAAA 11,045 ms → 1 ms; `unfix` removed it and domestic speed recovered. **Not yet verified:** plain `fix` without `--force` reproducing via antigravity — that is the 0.2.2 test. |

## Bugs found and fixed during this build (by actually building, not by review)

1. **Wrong NRPT CIM class (would have failed on Windows).** The first draft
   used `root\StandardCimv2\MSFT_DNSClientNRPTRule` with `CreateInstance` +
   `Put`, and set `ConfigOptions = 8`. Checking Microsoft Learn before
   shipping showed the real provider is `Root\Microsoft\Windows\Dns`,
   class `PS_DnsClientNrptRule`, with static methods `Add`/`Get`/`Remove`/`Set`
   ([Add method of the PS_DnsClientNrptRule class](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/dnsclientpsprov/add-ps-dnsclientnrptrule)).
   The `Name` GUID is **generated by the provider** and returned in
   `cmdletOutput` — the caller must not assign it. Fixed: `CreateNrptRule`
   now calls `Add` via `ManagementClass.InvokeMethod` and returns the
   provider-assigned Name; `DeleteOwnRuleByGuid` calls `Remove` by that Name
   after re-reading. `ConfigOptions` is no longer set (it is not an `Add`
   parameter; `NameServers` presence is what selects generic DNS).
2. **Wrong IPv6 family constant.** `GetBestInterfaceEx` was given a
   SOCKADDR_IN6 with `AF_INET6 = 10` (the Linux value). On Windows
   `AF_INET6 = 23`. Fixed (byte[0] = 23, address at offset 8).
3. **Test project could not reference the Core library** (NU1201: net8.0
   cannot reference net8.0-windows). Fixed by multi-targeting Core to
   `net8.0;net8.0-windows`; tests use the net8.0 build, the shipped binary
   uses the net8.0-windows build. Same source, no duplication.
4. **`SupportedOSPlatformVersion 10.0.17763.0` fails the build**
   (NETSDK1135: cannot exceed TargetPlatformVersion 7.0 for
   net8.0-windows). Removed; Win10/11-only is enforced at runtime and in
   docs, not by that property.
5. **`System.IO.FileSystem.AccessControl` has no 8.0.0** (latest is 5.0.0);
   and `Directory.CreateDirectory(path, DirectorySecurity)` does not exist
   in .NET 8 — the working form is `new DirectoryInfo(dir).Create(security)`.
6. Small compile errors fixed along the way: `UdpClient.SendAsync` overload,
   a `DnsStats` record/static-class name clash, `CleanupOwnRule` wrongly
   awaited as if async, missing `using Xunit;` in tests.

## Non-obvious decisions and their sources

- **NRPT via CIM `PS_DnsClientNrptRule.Add/Remove`, not registry writes and
  not PowerShell.** Microsoft Learn, "Add method of the PS_DnsClientNrptRule
  class": namespace `Root\Microsoft\Windows\Dns`, minimum client Windows 8.
  Registry writes under `Dnscache\Parameters\DnsPolicyConfig` are the
  storage format, not the API; the alpha correctly avoided them for writes.
- **`GenericDNSServers` is `REG_SZ`, semicolon-delimited, and ignored on
  Windows 7.** MS-GPNRPT §2.2.2.13 + footnote <17>. This is why Win7 is
  dropped, not a preference.
- **AAAA does not need an IPv6 DNS server.** Xray TUN docs + report §1.3:
  an IPv4 server answers AAAA records. IPv6 candidates are still detected
  and reported (improvement over the alpha), and may be written alongside
  verified IPv4 candidates.
- **Core binary location is not gated on `root\bin`.** v2rayN
  `CoreManager.Init` copies `bin/` to a storage location, so the core exe
  can legitimately live outside the install root; the binding evidence is
  parent=GUI + creation≥GUI + config under `root\binConfigs`. Source:
  v2rayN `CoreManager.cs` / `CoreInfoManager.cs` (via repository summary).
- **Working directory is the bin directory; config path is an absolute
  `binConfigs\config.json` argument.** Same source. The scan therefore
  accepts a quoted absolute config path, not only a bare `config.json`.
- **Diagnosis gates on the symptom, not the mechanism.** li's three controls
  all still fail (StrictRoute off, sing-box TUN, BlockAAAA on), so the Smart
  gate is "slow A_AAAA reproduced now", never "strict routing is on" or
  "core is Xray".
- **No 30 s idle cleanup.** Reconcile on start, network event, state change
  only. The alpha's 30 s reconcile re-ran a backend every 30 s while idle.
- **Service runs from Program Files, never from the v2rayN folder**, with
  the alpha's SDDL `D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)`.

## What we borrowed from the C++ 0.1.0-alpha — and what we deliberately changed

Source studied: `/tmp/dnsfix-cpp/v2rayN-DNS-Fix/` (zip SHA-256
`5ebff5e509595c97aa07e2d0c2291f8317b4cad50ae69a8a94d504b799f6e82c`).
The alpha is source-only, no compiled EXE, Windows compile not verified;
its 15 policy CHECKs were verified on Linux by the main agent, but those
test only the tiny decision function.

| Area | Verdict | Reason (merit, not language loyalty) |
|---|---|---|
| NRPT ownership: GUID as Name, Comment marker, re-read by GUID immediately before delete, never wildcard/collection delete, check effective policy after apply | **Adopted** | Already right. Implemented faithfully in `NrptOwnership` + `WindowsSystem` (with the correction that the GUID is provider-assigned, see bug 1). |
| Scan rigor: exactly 1 v2rayN.exe at bound root; core parent = GUI and CreationDate ≥ GUI; config only `binConfigs/config.json` or `configPre.json`, ≤ 4 MB, no reparse points, LastWrite ≤ core creation; TUN alias regex; adapter Up + IP matches a gateway; DNS candidate must route to that interface; other-VPN heuristic → AMBIGUOUS | **Adopted** | Already right and cheap to keep. Every rejection records its exact reason so li can see why detection said WAIT. |
| Install safety: Program Files DACL (SY/BA full, BU read+execute), quoted service path + verify on manage, refuse if service/dir already exists, owner.txt separate from root.txt | **Adopted** | Already right. DACL SDDL copied verbatim; owner/root split kept in `StateStore`. |
| Dirty flag set BEFORE mutation; stale-own-rule cleanup on service start; SCM restart actions; reconcile on network change | **Adopted** | Already right. Implemented as `dirty.flag` + `RecoverStaleRule` + `sc.exe failure … restart/3000/restart/10000/restart/30000`. |
| Emergency-Recover: preview-only by default, `-Apply` only after review | **Adopted** | Already right. Implemented as `emergency-recover` / `--apply`, including the service-binary-path check before touching anything. |
| Tests: unit tests for the decision function + mock tests for NRPT ownership | **Adopted** | Already right. 32 xUnit tests cover ownership, candidates, state machine, scan decisions, config parsing, stats, and Engine-with-fake. |
| Docs discipline: 30-item TEST-PLAN, SECURITY.md listing limits honestly, VERIFICATION.md separating verified vs untested | **Adopted** | Already right. This file follows the same honesty; see the verification table above and `SECURITY.md`. |
| C++ native binary + embedded PowerShell backend spawned every 2–4 s | **Improved (C# direct CIM)** | Same ownership semantics, but no `powershell.exe` per scan: `PS_DnsClientNrptRule.Add/Remove` are called directly through `System.Management`. Fewer moving parts, no script-injection surface, no per-scan process spawn. |
| Probe: only two fixed public domains, A_AAAA only, requires BOTH ≥ 5 s, no cache handling | **Improved** | A and AAAA probed separately, 2 domains × 2 samples, cold/warm kept apart, P50/P95/timeout-rate reported; verdict uses the worst sample, not "both ≥ 5 s". |
| IPv4-only (IPv6 DNS candidates rejected) | **Improved** | IPv6 TUN DNS (e.g. `fdfe:dcba:9876::2`) is detected, probed and may be written alongside verified IPv4 candidates. |
| Scan requires exactly one core | **Improved** | v2rayN runs main + pre-service cores (`CoreManager.LoadCore` → `CoreStart` + `CoreStartPreService`). All cores are scanned; the TUN one is picked; >1 READY candidate is AMBIGUOUS. |
| `LastWrite ≤ core creation` as a silent reject | **Improved** | Kept as a gate (config regeneration after core start is suspicious), but the exact skip reason is now recorded and shown by `detect`, so a false reject is diagnosable instead of silent. |
| Cleanup re-run every 30 s while idle | **Rejected** | Wasted CIM traffic for a state that cannot change while idle. Reconcile on start / network event / state change only. |
| Whole C++ approach as the product | **Not adopted as-is** | The alpha has no compiled EXE and no Windows verification, so it cannot be shipped directly. Its good ideas are adopted above; the language stays C#/.NET 8 per li's decision. **If Windows testing later shows the C# build hitting a real blocker while the C++ alpha compiles and passes the same tests, that evidence — not language loyalty — decides, and the recommendation will change.** |

## Known limits (honest list — do not ship past these without the Windows tests)

- The CIM `Add`/`Remove` calls, `GetBestInterfaceEx`, `NotifyIpInterfaceChange`,
  service install/start, and the Program Files DACL have **never run on
  Windows**. The first Windows run must be in a VM snapshot, `detect` first.
- `PS_DnsClientNrptRule.Add` parameter `NameEncoding` is left unset (provider
  default). If the provider requires it, `Add` will return non-zero and `fix`
  will report the failure and clean up — it will not silently claim success.
- NRPT is persistent: a crash between `Add` and verification, a power loss,
  or a damaged `owner.txt` can leave a rule behind. `emergency-recover`
  exists for exactly that case; it refuses to act when the owner record is
  missing or the service path mismatches.
- Process parent/creation/config evidence gives high-confidence ownership,
  not proof that an adapter is exclusively owned by that core. Unknown core
  names, renamed binaries, or a second v2rayN install make the scan say
  WAIT/AMBIGUOUS rather than guess.
- `LastWriteTime ≤ core creation` can false-reject if v2rayN regenerates the
  config after starting the core. The rejection reason is logged; if it fires
  on li's real machine, the gate should be softened to a warning.
- No code signing yet. Do not distribute the EXE publicly until it is signed
  and the Windows test plan (TEST-PLAN.md) is actually executed.
- No telemetry, no uploads, no node credentials/UUIDs/subscription URLs are
  read or stored. The config reader only touches TUN inbound fields.

## Test plan (Windows — not executed)

See `TEST-PLAN.md` (30 items, adapted from the alpha's plan and extended for
the C# paths: CIM Add/Remove, multi-core, IPv6 candidates, Smart-gate
behaviour with all three controls failing, dirty-flag crash recovery).

## Files

```
src/DnsFix.sln
src/DnsFix.Core/        Models, NrptOwnership, StateMachine, DnsCandidateResolver,
                        RawDnsProbe, SystemDiagnosis, DnsStats, CoreConfigReader,
                        Scan, WindowsSystem, StateStore, Engine
src/DnsFix/             Program (CLI + install/uninstall/emergency-recover),
                        Worker (service host)
src/DnsFix.Tests/       FakeWindowsSystem + 32 xUnit tests
BUILD.md  PR-DRAFT.md  TEST-PLAN.md  SECURITY.md  README.md
```
