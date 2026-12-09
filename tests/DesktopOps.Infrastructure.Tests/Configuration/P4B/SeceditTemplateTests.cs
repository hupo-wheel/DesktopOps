using DesktopOps.Infrastructure.Configuration.P4B;
using DesktopOps.Infrastructure.Manifests.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed class SeceditTemplateTests
{
    [Fact]
    public void Build_Emits_All_Sections_And_Codes()
    {
        var manifest = new SecurityBaselineManifest
        {
            SystemAccess = new SystemAccessSection
            {
                MinimumPasswordLength = 12,
                PasswordComplexity = true,
                MaximumPasswordAge = 90,
                LockoutBadCount = 5,
                LockoutDuration = 15,
                ResetLockoutCount = 15
            },
            Audit = new AuditSection { Logon = "success-failure", AccountLogon = "failure" }
        };

        var text = SeceditTemplate.Build(manifest);

        text.Should().Contain("[Unicode]").And.Contain("Unicode=yes");
        text.Should().Contain("[Version]");
        text.Should().Contain("[System Access]");
        text.Should().Contain("MinimumPasswordLength=12");
        text.Should().Contain("PasswordComplexity=1");
        text.Should().Contain("LockoutBadCount=5");
        text.Should().Contain("[Event Audit]");
        text.Should().Contain("AuditLogonEvents=3");
        text.Should().Contain("AuditAccountLogon=2");
    }

    [Fact]
    public void Build_Formats_Registry_And_Privilege_Sections()
    {
        var manifest = new SecurityBaselineManifest
        {
            SystemAccess = new SystemAccessSection { MinimumPasswordLength = 8 },
            RegistryValues =
            [
                new SecurityRegistryItem { Id = "dword", Path = @"MACHINE\Software\X", Type = 4, Value = "1" },
                new SecurityRegistryItem { Id = "sz", Path = @"MACHINE\Software\Y", Type = 1, Value = "Hello" }
            ],
            PrivilegeRights =
            [
                new PrivilegeRightItem { Id = "shutdown", Name = "SeShutdownPrivilege", Members = ["Administrators"] }
            ]
        };

        var text = SeceditTemplate.Build(manifest);

        text.Should().Contain(@"MACHINE\Software\X=4,1");
        text.Should().Contain("MACHINE\\Software\\Y=1,\"Hello\"");
        text.Should().Contain("[Privilege Rights]");
        text.Should().Contain("SeShutdownPrivilege=Administrators");
    }

    [Fact]
    public void BuildChecks_Maps_Expected_Values()
    {
        var manifest = new SecurityBaselineManifest
        {
            SystemAccess = new SystemAccessSection
            {
                MinimumPasswordLength = 12,
                PasswordComplexity = false
            },
            Audit = new AuditSection { Logon = "success" }
        };

        var checks = SeceditTemplate.BuildChecks(manifest);

        checks.Should().Contain(("minimumPasswordLength", "MinimumPasswordLength", "12"));
        checks.Should().Contain(("passwordComplexity", "PasswordComplexity", "0"));
        checks.Should().Contain(("auditLogon", "AuditLogonEvents", "1"));
    }

    [Fact]
    public void Build_Rejects_Unknown_Audit_Value()
    {
        var manifest = new SecurityBaselineManifest
        {
            SystemAccess = new SystemAccessSection { MinimumPasswordLength = 8 },
            Audit = new AuditSection { Logon = "sometimes" }
        };

        var act = () => SeceditTemplate.Build(manifest);

        act.Should().Throw<ArgumentException>().WithMessage("*sometimes*");
    }
}
