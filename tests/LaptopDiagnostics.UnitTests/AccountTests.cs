using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Identity;

namespace LaptopDiagnostics.UnitTests;

public sealed class AccountTests
{
    [Theory]
    [InlineData("a_1", true)]
    [InlineData("Admin.Test-09", true)]
    [InlineData("01234567890123456789012345678901", true)]
    [InlineData("012345678901234567890123456789012", false)]
    [InlineData(null, false)]
    [InlineData("ab", false)]
    [InlineData("jan kowalski", false)]
    [InlineData("a@b", false)]
    [InlineData("paweł", false)]
    [InlineData("abc+", false)]
    [InlineData("abc ", false)]
    public void LoginFormat(string? login, bool valid) => Assert.Equal(valid, AccountRules.ValidLogin(login));

    [Theory]
    [InlineData(null)]
    [InlineData("12345")]
    [InlineData("135794268")]
    [InlineData("１２３４９７")]
    [InlineData("987a12")]
    [InlineData("000000")]
    [InlineData("77777777")]
    [InlineData("123456")]
    [InlineData("654321")]
    [InlineData("23456789")]
    [InlineData("7890123")]
    public void RejectsWeakPins(string? pin) => Assert.False(AccountRules.ValidPin(pin));

    [Fact]
    public void PinIsSaltedAndLocksSeparatelyUntilReset()
    {
        var pins = new AgentPin(new PasswordHasher<ApplicationUser>());
        var user = new ApplicationUser { AccessFailedCount = 2 };
        Assert.True(pins.Set(user, "205146"));
        var first = user.PinHash;
        Assert.NotNull(user.PinChangedAtUtc);
        Assert.NotEqual("205146", first);
        Assert.True(pins.Set(user, "205146"));
        Assert.NotEqual(first, user.PinHash);
        Assert.False(pins.Check(user, "219451"));
        Assert.True(pins.Check(user, "205146"));
        Assert.Equal(0, user.PinFailures);
        for (int i = 0; i < 5; i++) Assert.False(pins.Check(user, "219451"));
        Assert.False(pins.Check(user, "205146"));
        Assert.Equal(5, user.PinFailures);
        Assert.Equal(2, user.AccessFailedCount);
        Assert.Null(user.LockoutEnd);
        AgentPin.Reset(user);
        Assert.Null(user.PinHash);
        Assert.Equal(0, user.PinFailures);
        Assert.False(pins.Check(user, "205146"));
        Assert.True(pins.Set(user, "20514671"));
        Assert.True(pins.Check(user, "20514671"));
    }

    [Fact]
    public void ProtectsSelfAndLastActiveAdmin()
    {
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        Assert.False(AccountRules.CanRestrict(actor, actor, true, 2));
        Assert.False(AccountRules.CanRestrict(actor, other, true, 1));
        Assert.True(AccountRules.CanRestrict(actor, other, true, 2));
        Assert.True(AccountRules.CanRestrict(actor, other, false, 1));
    }
}
