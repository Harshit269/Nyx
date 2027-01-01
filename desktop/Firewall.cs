using System.Diagnostics;

namespace PhoneBridge;

/// <summary>
/// Windows Firewall and Nyx. Pairing and finding the phone need the phone's announcements to
/// get in. Windows asks once per program; if that question went unanswered (it often opens
/// behind other windows) or someone allowed only "private" networks while Windows calls the
/// home Wi-Fi "public" (its default for a new network), Windows quietly blocks them, and Nyx
/// would just never see the phone. This notices, and fixes it with one Windows question.
/// </summary>
public static class Firewall
{
    public const string Arg = "--allow-firewall";

    /// <summary>True when Windows is (or will be) blocking the phone's announcements to this Nyx. Null if we can't tell.</summary>
    public static bool? Blocked()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return null;
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) return null;
            dynamic policy = Activator.CreateInstance(type)!;
            int profiles = policy.CurrentProfileTypes; // the network(s) this laptop is on now
            // a firewall that's off for every current network blocks nothing
            bool anyOn = false;
            foreach (int p in new[] { 1, 2, 4 })
                if ((profiles & p) != 0 && policy.FirewallEnabled[p]) anyOn = true;
            if (!anyOn) return false;
            bool allowed = false, blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                if (app == null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.Direction != 1 || !rule.Enabled) continue; // inbound, switched on
                if (((int)rule.Profiles & profiles) == 0) continue;  // not for this network
                if (rule.Action == 0) blocked = true; else allowed = true;
            }
            return blocked || !allowed;
        }
        catch (Exception ex) { Diag.Log("firewall: couldn't check (" + ex.GetType().Name + ")"); return null; }
    }

    /// <summary>Asks Windows (one admin question) to let this Nyx in on every kind of network.</summary>
    public static async Task<string?> AllowAsync()
    {
        var (code, problem) = await AdminSetup.RunAsync(TimeSpan.FromMinutes(2), Arg);
        if (problem != null) return problem;
        return code == 0 ? null : "Windows didn't take the change (" + code + ").";
    }

    /// <summary>In the admin copy: replace this exe's inbound rules (including any Block) with one Allow.</summary>
    public static int RunElevated()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return 2;
        int Netsh(params string[] a)
        {
            var psi = new ProcessStartInfo(Sys.Tool("netsh.exe")) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var x in a) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi)!;
            p.WaitForExit(20_000);
            return p.ExitCode;
        }
        Netsh("advfirewall", "firewall", "delete", "rule", "name=all", "dir=in", "program=" + exe);
        return Netsh("advfirewall", "firewall", "add", "rule", "name=Nyx", "dir=in", "action=allow",
            "program=" + exe, "enable=yes", "profile=any", "description=Lets your phone find and link to Nyx on this laptop.");
    }
}
