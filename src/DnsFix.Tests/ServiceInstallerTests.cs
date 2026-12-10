using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.2.3: the service install copied ONE file (DnsFix.exe) into
/// Program Files, so the service could not load DnsFix.dll / runtimeconfig
/// and SCM failed the start with 1053 on li's real machine. These tests
/// prove the fix against the fake system + temp directories: install copies
/// the WHOLE publish folder, refuses when a required file is missing (and
/// registers no service), and finds v2rayN via the running process when no
/// --v2rayn-dir is given.</summary>
public sealed class ServiceInstallerTests
{
    private static (FakeWindowsSystem Fake, StateStore Store, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return (new FakeWindowsSystem(), new StateStore(dir), dir);
    }

    private static string FakeCreateProtectedDir(string programFilesDir)
    {
        var dir = Path.Combine(programFilesDir, ServiceInstaller.InstallDirName);
        // Mirror the real WindowsSystem.CreateProtectedDirectory: refuse
        // when the directory already exists, so the reuse path in Install
        // (catch + IsOursInstallDirectory) is actually exercised.
        if (Directory.Exists(dir))
            throw new InvalidOperationException("Protected directory already exists; inspect it manually, refusing to overwrite.");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string MakePublish(string dir, bool withRuntimeconfig = true)
    {
        var src = Path.Combine(dir, "publish");
        Directory.CreateDirectory(src);
        foreach (var f in ServiceInstaller.RequiredFiles)
        {
            if (f == "DnsFix.runtimeconfig.json" && !withRuntimeconfig) continue;
            File.WriteAllText(Path.Combine(src, f), "fake-" + f);
        }
        // Extra dependency DLLs, like the real 222-file publish folder.
        File.WriteAllText(Path.Combine(src, "System.Management.dll"), "fake");
        File.WriteAllText(Path.Combine(src, "Microsoft.Extensions.Hosting.dll"), "fake");
        return src;
    }

    private static string MakeV2rayNDir(string dir)
    {
        var root = Path.Combine(dir, "v2rayn");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "v2rayN.exe"), "fake");
        return root;
    }

    [Fact]
    public void Install_CopiesWholePublishFolder_NotJustExe()
    {
        var (fake, store, dir) = Make();
        try
        {
            var src = MakePublish(dir);
            var root = MakeV2rayNDir(dir);
            var pf = Path.Combine(dir, "Program Files");
            var (installed, _) = ServiceInstaller.Install(fake, store, src, pf, root, FakeCreateProtectedDir);
            Assert.True(fake.ServiceInstalled);
            Assert.Equal(Path.Combine(pf, ServiceInstaller.InstallDirName, "DnsFix.exe"), installed);
            var dest = Path.Combine(pf, ServiceInstaller.InstallDirName);
            foreach (var f in ServiceInstaller.RequiredFiles)
                Assert.True(File.Exists(Path.Combine(dest, f)), "missing in destination: " + f);
            Assert.True(File.Exists(Path.Combine(dest, "System.Management.dll")));
            Assert.True(File.Exists(Path.Combine(dest, "Microsoft.Extensions.Hosting.dll")));
            Assert.Equal(root, store.ReadRoot());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Install_MissingRuntimeconfig_RefusesAndRegistersNoService()
    {
        var (fake, store, dir) = Make();
        try
        {
            var src = MakePublish(dir, withRuntimeconfig: false);
            var root = MakeV2rayNDir(dir);
            var pf = Path.Combine(dir, "Program Files");
            var ex = Assert.Throws<InvalidOperationException>(() =>
                ServiceInstaller.Install(fake, store, src, pf, root, FakeCreateProtectedDir));
            Assert.Contains("DnsFix.runtimeconfig.json", ex.Message);
            Assert.False(fake.ServiceInstalled);
            Assert.False(Directory.Exists(Path.Combine(pf, ServiceInstaller.InstallDirName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ResolveV2rayNRoot_FindsRunningProcess_WhenNoFlagGiven()
    {
        var (fake, store, dir) = Make();
        try
        {
            // No flag, no stored root — the ONLY evidence is the running process.
            var root = Path.Combine(dir, "v2rayn");
            fake.Processes.Add(new CoreProcessInfo(100, "v2rayN.exe",
                Path.Combine(root, "v2rayN.exe"), 0, DateTimeOffset.UtcNow, "v2rayN.exe"));
            // The process path must really exist for the resolver to accept it.
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "v2rayN.exe"), "fake");
            Assert.Equal(root, ServiceInstaller.ResolveV2rayNRoot(null, fake, store));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ResolveV2rayNRoot_ReturnsNull_WhenNothingFound()
    {
        var (fake, store, dir) = Make();
        try
        {
            Assert.Null(ServiceInstaller.ResolveV2rayNRoot(null, fake, store));
            Assert.Null(ServiceInstaller.ResolveV2rayNRoot("/nonexistent", fake, store));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RemoveInstallDirectory_DeletesOwnFolder_RefusesForeignContent()
    {
        var (_, _, dir) = Make();
        try
        {
            var pf = Path.Combine(dir, "Program Files");
            var installDir = Path.Combine(pf, ServiceInstaller.InstallDirName);
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "DnsFix.exe"), "fake");
            File.WriteAllText(Path.Combine(installDir, "DnsFix.dll"), "fake");
            var (deleted, reason) = ServiceInstaller.RemoveInstallDirectory(pf);
            Assert.True(deleted);
            Assert.Null(reason);
            Assert.False(Directory.Exists(installDir));

            // Foreign content: another exe in the folder -> refuse, leave it.
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "DnsFix.exe"), "fake");
            File.WriteAllText(Path.Combine(installDir, "something-else.exe"), "foreign");
            var (deleted2, reason2) = ServiceInstaller.RemoveInstallDirectory(pf);
            Assert.False(deleted2);
            Assert.Contains("did not put there", reason2);
            Assert.True(Directory.Exists(installDir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Install_ReusesExistingOwnDirectory_LeftByBroken022Install()
    {
        // li's exact 0.2.2 state: service uninstalled, but
        // C:\Program Files\v2rayN-DNS-Fix\ still exists holding only the
        // lone DnsFix.exe that could never start. A 0.2.3 install must not
        // fail on "already exists" for that directory.
        var (fake, store, dir) = Make();
        try
        {
            var src = MakePublish(dir);
            var root = MakeV2rayNDir(dir);
            var pf = Path.Combine(dir, "Program Files");
            var installDir = Path.Combine(pf, ServiceInstaller.InstallDirName);
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "DnsFix.exe"), "old lone exe");
            var (installed, _) = ServiceInstaller.Install(fake, store, src, pf, root, FakeCreateProtectedDir);
            Assert.True(fake.ServiceInstalled);
            Assert.True(File.Exists(Path.Combine(installDir, "DnsFix.runtimeconfig.json")));
            Assert.Equal(Path.Combine(installDir, "DnsFix.exe"), installed);
        }
        finally { Directory.Delete(dir, true); }
    }
}
