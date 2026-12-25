using Control.Controllers;
using Control.Data.Context;
using Control.Security;
using Control.Services;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

public static class AccessAccountSettingsRegressionTests
{
    private const string _shortPassword = "Fixture8";
    private const string _longPassword = "Fixture-password-long";

    public static void VerifyPasswordPolicy()
    {
        Assert(new AccessOptions().MinimumPasswordLength == 12, "The default account creation policy must remain twelve characters.");
        foreach (int minimum in new[] { 7, 129 })
        {
            AccessOptions invalid = new() { MinimumPasswordLength = minimum };
            Assert(!Validator.TryValidateObject(invalid, new ValidationContext(invalid), [], true), "Invalid password length configuration must fail options validation.");
        }

        MethodInfo validate = Helper("ValidatePassword");
        Assert((string?)validate.Invoke(null, [_shortPassword, 8]) == _shortPassword, "An explicitly selected eight-character minimum must accept an eight-character password.");
        foreach ((string? password, int minimum) in new (string?, int)[]
        {
            (_shortPassword, 12),
            ("1234567", 8),
            (null, 8),
            (new string('x', 129), 8),
            ("Fixture\n", 8),
        })
        {
            try
            {
                validate.Invoke(null, [password, minimum]);
            }
            catch (TargetInvocationException error) when (error.InnerException is AccessStoreException { Kind: AccessStoreErrorKind.Validation })
            {
                continue;
            }

            throw new InvalidOperationException("The configured account creation password policy must reject invalid input.");
        }

        string stored = (string)Helper("HashPassword").Invoke(null, [_shortPassword])!;
        MethodInfo verify = Helper("VerifyPassword");
        Assert((bool)verify.Invoke(null, [_shortPassword, stored])!, "Existing eight-character credentials must still verify after increasing the creation policy.");
        Assert(!(bool)verify.Invoke(null, ["Wrong123", stored])!, "An incorrect password must not verify.");
        Console.WriteLine("PASS access: configurable password creation minimum, bounds and unchanged credential verification");
    }

    public static async Task RunAsync(ControlDatabase database, AdminActor administrator)
    {
        AccessStore strict = new(database, Options.Create(new AccessOptions()));
        AccessStore relaxed = new(database, Options.Create(new AccessOptions { MinimumPasswordLength = 8 }));
        await ExpectAsync(
            () => strict.CreateUserAsync(new("short-default", "Short", _shortPassword, "reader", true, false, ["node-a"]), administrator, "short-default-refused"),
            AccessStoreErrorKind.Validation);
        AdminUserResponse original = await relaxed.CreateUserAsync(new("rename-source", "Rename fixture", _shortPassword, "reader", true, false, ["node-a"]), administrator, "rename-create");
        AdminLoginResult before = await LoginAsync(strict, original.UserName, _shortPassword);
        AdminUserResponse renamed = await relaxed.UpdateUserAsync(
            original.Id,
            Update(original) with { UserName = " RENAMED-ACCOUNT " },
            administrator,
            "rename-account");
        Assert(renamed.Id == original.Id && renamed.UserName == "renamed-account" && renamed.Revision == original.Revision + 1, "Renaming must preserve account identity, normalize the name and increment the revision.");
        Assert(renamed.Role == original.Role && renamed.Nodes.SequenceEqual(original.Nodes), "Renaming must preserve the account role and scope.");
        Assert(await strict.AuthenticateSessionAsync(before.Token) is null, "Renaming must revoke the account's existing sessions.");
        Assert(await strict.LoginAsync(original.UserName, _shortPassword, "renamed-old-name") is null, "The old username must stop authenticating.");
        AdminLoginResult current = await LoginAsync(strict, renamed.UserName, _shortPassword);
        await ExpectAsync(
            () => relaxed.UpdateUserAsync(renamed.Id, Update(original) with { UserName = "stale-name" }, administrator, "rename-stale"),
            AccessStoreErrorKind.Conflict);
        await ExpectAsync(
            () => relaxed.UpdateUserAsync(renamed.Id, Update(renamed) with { UserName = administrator.UserName }, administrator, "rename-duplicate"),
            AccessStoreErrorKind.Conflict);
        await ExpectAsync(
            () => relaxed.UpdateUserAsync(renamed.Id, Update(renamed) with { UserName = " " }, administrator, "rename-empty"),
            AccessStoreErrorKind.Validation);
        Assert(await strict.AuthenticateSessionAsync(current.Token) is not null, "Failed rename transactions must not revoke sessions.");
        AdminUserResponse unchanged = (await strict.GetUserAsync(renamed.Id))!;
        Assert(unchanged.UserName == renamed.UserName && unchanged.Revision == renamed.Revision, "Conflicting and invalid renames must not persist partial account changes.");
        await ExpectAsync(
            () => strict.UpdateUserAsync(renamed.Id, Update(renamed) with { Password = _shortPassword }, administrator, "short-update-default"),
            AccessStoreErrorKind.Validation);
        AdminUserResponse passwordChanged = await relaxed.UpdateUserAsync(
            renamed.Id,
            Update(renamed) with { Password = _longPassword },
            administrator,
            "rename-password-update");
        Assert(passwordChanged.UserName == renamed.UserName, "Omitting username during an update must preserve it.");
        Assert(await strict.AuthenticateSessionAsync(current.Token) is null, "Password changes must continue revoking all existing account sessions.");
        AdminLoginResult after = await LoginAsync(strict, renamed.UserName, _longPassword);
        await VerifyLoginMessagesAsync(database, strict, renamed.UserName);
        AdminSessionAuthentication session = (await strict.AuthenticateSessionAsync(after.Token))!;
        await strict.LogoutAsync(session.SessionHash, session.Actor, "rename-test-logout");
        Console.WriteLine("PASS access MySQL: username rename preserves identity, rejects conflicts, revokes sessions and supports configured eight-character credentials");
    }

    private static async Task VerifyLoginMessagesAsync(ControlDatabase database, AccessStore access, string userName)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        AdminAccessService service = new(access, new AuditWriter(database));
        try
        {
            foreach ((string culture, string expected) in new[]
            {
                ("zh-CN", "用户名或密码错误"),
                ("en-US", "Incorrect username or password."),
            })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                foreach (string name in new[] { userName, "login-message-missing-user" })
                {
                    AdminServiceResult<LoginResponse> result = await service.LoginAsync(new(name, "Incorrect-fixture-password"), "login-message-test", default);
                    Assert(!result.IsSuccess && result.ErrorResult?.StatusCode == 401, "Invalid credentials must remain HTTP 401.");
                    JsonElement envelope = JsonSerializer.SerializeToElement(result.ErrorResult!.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    Assert(envelope.GetProperty("message").GetString() == expected, "Incorrect passwords and unknown users must share the localized login-specific message.");
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Console.WriteLine("PASS access MySQL: localized incorrect-credentials message is identical for unknown users and wrong passwords");
    }

    private static MethodInfo Helper(string name)
    {
        return typeof(AccessStore).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Expected the account credential helper.");
    }

    private static UpdateAdminUserInput Update(AdminUserResponse user)
    {
        return new(user.Revision, user.DisplayName, null, user.Role, user.Enabled, user.AllNodes, user.Nodes);
    }

    private static async Task<AdminLoginResult> LoginAsync(AccessStore access, string name, string password)
    {
        return await access.LoginAsync(name, password, "account-settings-login")
            ?? throw new InvalidOperationException("Expected account settings fixture login.");
    }

    private static async Task ExpectAsync(Func<Task> action, AccessStoreErrorKind kind)
    {
        try
        {
            await action();
        }
        catch (AccessStoreException error) when (error.Kind == kind)
        {
            return;
        }

        throw new InvalidOperationException($"Expected account error {kind}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
