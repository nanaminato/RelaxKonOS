using RelaxKonOS.PrivilegedHelper;

internal static class FrpcAppliedStateChecks
{
    internal static async Task RunAsync()
    {
        var login = new FrpcLogin();
        TestAssert.Assert(login.Observe("private payload") == "FRP runtime activity." &&
            login.State == FrpcLoginState.Unknown, "Activity alone must not prove login.");
        TestAssert.Assert(login.Observe("LOGIN TO SERVER SUCCESS id=private") == "FRP connected." &&
            login.State == FrpcLoginState.Connected, "Login not observed.");
        TestAssert.Assert(login.Observe("login to server failed: private") == "FRP authentication failed." &&
            login.Observe("retry") == "FRP runtime activity." && login.State == FrpcLoginState.AuthenticationFailed,
            "Failure must supersede a prior login without exposing details.");
        login.Observe("login to server success");
        login.Observe("unrelated");
        TestAssert.Assert(login.State == FrpcLoginState.Connected, "Old authentication failure masked reconnect.");
        TestAssert.Assert(login.Observe("connect to server error: dial tcp private: connection refused") ==
            "FRP connection failed." && login.State == FrpcLoginState.ConnectionFailed,
            "Connection loss must be distinct from authentication failure.");
        login.Observe("authentication failed");
        TestAssert.Assert(login.State == FrpcLoginState.AuthenticationFailed && new FrpcLogin().State == FrpcLoginState.Unknown,
            "Login state leaked across process generations.");
        Console.WriteLine("PASS managed FRPC login, failure, reconnect, redaction and process isolation.");

        FrpcInstanceChecks.Run();
        FrpcSystemdChecks.Run();
        FrpcWindowsChecks.Run();
        if (OperatingSystem.IsWindows()) await FrpcWindowsChecks.CheckProtectionAsync();
        await FrpcObservationChecks.RunAsync();
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), Revision = 1 };
        var first = new TunnelDefinition { Id = Guid.NewGuid(), ServerProfileId = profile.Id, Revision = 1, Enabled = true };
        var second = new TunnelDefinition { Id = Guid.NewGuid(), ServerProfileId = profile.Id, Revision = 1, Enabled = false };
        var applied = FrpcAppliedState.Fingerprint(profile, [first, second], "protected-token-a");
        var desired = FrpcAppliedState.Fingerprint(profile, [second, first], "protected-token-a");
        TestAssert.Assert(FrpcAppliedState.Project(TunnelConnectionState.Connected, applied, desired, true) == TunnelConnectionState.Connected, "Order changes must not invalidate identical applied definitions.");
        TestAssert.Assert(FrpcAppliedState.Project(TunnelConnectionState.Connected, applied, desired, false) == TunnelConnectionState.Disconnected, "Disabled definitions must not inherit a connected label.");
        first.Revision++;
        desired = FrpcAppliedState.Fingerprint(profile, [first, second], "protected-token-a");
        TestAssert.Assert(FrpcAppliedState.Project(TunnelConnectionState.Connected, applied, desired, true) == TunnelConnectionState.SavedNotApplied, "An old connected process falsely claimed a changed definition was applied.");
        first.Revision--; profile.Revision++;
        TestAssert.Assert(FrpcAppliedState.Fingerprint(profile, [first, second], "protected-token-a") != applied, "Profile changes were not tracked.");
        profile.Revision--;
        TestAssert.Assert(FrpcAppliedState.Fingerprint(profile, [first], "protected-token-a") != applied, "Removed or moved definitions were not tracked.");
        TestAssert.Assert(FrpcAppliedState.Fingerprint(profile, [first, second], "protected-token-b") != applied, "Token rotation without profile revision change was not tracked.");
        TestAssert.Assert(FrpcAppliedState.Project(TunnelConnectionState.Starting, null, desired, true) == TunnelConnectionState.Unknown, "A recovered process with unknown applied identity was labeled applied.");
        TestAssert.Assert(FrpcAppliedState.Project(TunnelConnectionState.Disconnected, applied, desired, true) == TunnelConnectionState.Disconnected, "A stopped process was labeled connected.");
    }
}
