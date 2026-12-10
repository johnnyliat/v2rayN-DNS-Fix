# Security design and known limits (0.2.1)

## Protections implemented

1. The service runs only from `C:\Program Files\v2rayN-DNS-Fix` with the
   DACL `D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)`
   (SYSTEM + Administrators full, Users read+execute). Install refuses when
   the service or the directory already exists. The service binary path is
   quoted and verified before management operations.
2. NRPT is written through the DnsClient CIM provider
   (`PS_DnsClientNrptRule.Add/Remove`, `Root\Microsoft\Windows\Dns`) called
   directly from C#. No `powershell.exe` is spawned, no script is embedded,
   no user-supplied command is ever executed. No remote downloads, no auto
   update.
3. One install GUID (`owner.txt`, kept separate from `root.txt`); every rule
   we create carries `Owner=v2rayN-DNS-Fix; InstallId=<guid>` in its Comment
   and the provider-assigned GUID as its Name. Deletion re-reads the rule by
   GUID and re-verifies ownership first. There is no wildcard or
   collection delete anywhere in the code. Only local rules are written;
   GPO rules are never written.
4. Before writing: foreign global `.` rules, domain-joined machines, and
   GPO NRPT all stop the operation. After writing: the rule is re-read and
   the effective policy is checked. Only a single, attributable TUN
   candidate is ever used; unverified DNS candidates are never written.
5. A dirty flag is set *before* mutation. Normal exit, service stop, service
   start, and SCM crash-restart all attempt cleanup of our own rule; the
   user can run `emergency-recover` (preview-only by default). Cleanup
   failure never claims success.
6. v2rayN, physical adapter DNS, IPv6, firewall, routes, and the system DNS
   cache are not modified. No remote logging. Logs contain status and DNS
   candidates only — never full configs, node credentials, or domains the
   user visited. Log rotates at 512 KiB.

## What cannot be guaranteed

- **No Windows testing yet.** The CIM calls, service recovery, permissions,
  install/uninstall, and every DNS result are unconfirmed on Windows.
- NRPT is persistent state. Between a service crash and SCM recovery,
  between a power loss and reboot, or if the service/owner record is
  damaged, a rule can be left behind. The health check is not real-time;
  cleanup time includes CIM call time. No second-level guarantee is made.
  A timed-out CIM call does not prove the underlying write was cancelled;
  the post-write check is responsible for catching it.
- There is no system transaction between checking policy and creating a
  rule; an external admin could change NRPT in between. A conflict found
  while running removes our own rule, but the race window cannot be fully
  excluded.
- Process parentage, config files, and IP/route checks give high-confidence
  ownership, not proof that an adapter is exclusively owned by one process.
  Unknown configs, renamed core binaries, or other VPNs can cause a
  miss. The `LastWriteTime ≤ core creation` gate can false-reject if v2rayN
  regenerates the config after starting the core — the rejection reason is
  logged so it can be diagnosed.
- SYSTEM reads a limited JSON file from the bound directory. UNC paths,
  non-fixed disks, and detected reparse points are refused, but a TOCTOU
  risk remains, and a low-privilege local user who can write the portable
  v2rayN directory could influence what is read. This version is for a
  trusted single-user test environment only, not a multi-tenant or
  enterprise permission boundary. Before a public release, scanning/JSON
  reading should be isolated to a non-elevated process, and the service
  DACL and installer copy race should be independently reviewed.
- Global NRPT affects the whole machine. A route check is not proof of WFP
  pass-through and not proof of no leak; the other-VPN check is a heuristic
  and can miss. Do not advertise this tool as DNS leak prevention or a
  general security product. Default/candidate DNS probes query public
  domains through the existing DNS path; cache can confuse cause and
  effect — ETW/packet capture is needed to confirm the actual query path.
- No code signing yet. Do not bypass security software or execution policy.
  Sign with a trusted certificate, verify package hashes, and get an
  independent security review before any public release.
- Install/uninstall do not support automatic overwrite, hot upgrade, or
  deleting retained diagnostic files. If install fails and leaves a
  protected directory, check for a service/rule/owner first; do not delete
  the directory and lose the recovery identifier.
