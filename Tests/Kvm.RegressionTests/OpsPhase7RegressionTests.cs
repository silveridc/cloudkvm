using Control.Security;
using Control.Services;

public static class OpsPhase7RegressionTests
{
    public static void Run()
    {
        VerifyPermissions();
        VerifyTotpRfc6238();
        VerifyAlertsAndWebhookSsrfGuard();
        Console.WriteLine("PASS ops phase 7: alert permissions, RFC 6238 TOTP generation/verification/drift, threshold evaluation & webhook SSRF guard");
    }

    private static void VerifyPermissions()
    {
        Assert(AdminPermissions.IsKnown(AdminPermissions.Alerts.Read), "alerts.read must be registered.");
        Assert(AdminPermissions.IsKnown(AdminPermissions.Alerts.Manage), "alerts.manage must be registered.");
        Assert(AdminPermissions.IsGlobal(AdminPermissions.Alerts.Read), "alerts.read must be global.");
        Assert(AdminPermissions.IsGlobal(AdminPermissions.Alerts.Manage), "alerts.manage must be global.");
        Assert(AdminPermissions.ForRole("administrator").Contains("alerts.manage", StringComparer.Ordinal), "Administrator must hold alerts.manage.");
        Assert(!AdminPermissions.ForRole("reader").Contains("alerts.manage", StringComparer.Ordinal), "Reader must not hold alerts.manage.");
    }

    private static void VerifyTotpRfc6238()
    {
        string secret = TotpUtility.GenerateSecretBase32();
        Assert(secret.Length >= 26, "Generated Base32 secret must be strong.");
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(1735100000);
        string code = TotpUtility.ComputeCode(secret, now);
        Assert(code.Length == 6 && code.All(char.IsAsciiDigit), "TOTP code must be 6 digits.");
        Assert(TotpUtility.VerifyCode(secret, code, now), "Exact-step TOTP code must verify.");
        Assert(TotpUtility.VerifyCode(secret, code, now.AddSeconds(30)), "Adjacent-step TOTP code within drift must verify.");
        Assert(!TotpUtility.VerifyCode(secret, code, now.AddMinutes(5)), "Expired TOTP code outside drift must fail.");
        Assert(!TotpUtility.VerifyCode(secret, "abcdef", now), "Non-numeric TOTP code must fail.");
        string uri = TotpUtility.BuildOtpAuthUri("KvmControl", "admin", secret);
        Assert(uri.StartsWith("otpauth://totp/KvmControl:admin?secret=", StringComparison.Ordinal), "otpauth URI format mismatch.");
    }

    private static void VerifyAlertsAndWebhookSsrfGuard()
    {
        Assert(AlertEvaluatorService.EvaluateCondition("cpu", 90, 85), "CPU >= threshold must fire.");
        Assert(!AlertEvaluatorService.EvaluateCondition("cpu", 50, 85), "CPU < threshold must not fire.");
        Assert(AlertEvaluatorService.EvaluateCondition("offline", 1.0, 1.0), "Offline node must fire.");
        Assert(AlertEvaluatorService.IsSafeWebhookUrl("https://hooks.example.com/alert"), "External HTTPS webhook must be allowed.");
        Assert(!AlertEvaluatorService.IsSafeWebhookUrl("http://127.0.0.1:8080/hook"), "Loopback IP webhook must be rejected.");
        Assert(!AlertEvaluatorService.IsSafeWebhookUrl("http://localhost/hook"), "Localhost webhook must be rejected.");
        Assert(!AlertEvaluatorService.IsSafeWebhookUrl("file:///etc/passwd"), "Non-HTTP webhook scheme must be rejected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
