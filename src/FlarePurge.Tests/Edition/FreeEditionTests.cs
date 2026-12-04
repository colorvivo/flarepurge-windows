using System;
using FlarePurge.Core.Edition;
using FlarePurge.Edition;
using FluentAssertions;
using Xunit;

namespace FlarePurge.Tests.Edition;

/// <summary>The open-source build's edition module adds nothing and sells nothing.</summary>
public class FreeEditionTests
{
    private readonly IEdition _edition = EditionModule.Create();

    [Fact]
    public void IsFree_AndNotSubscribable()
    {
        _edition.Kind.Should().Be(EditionKind.Free);
        _edition.Entitlement.Should().BeOfType<Entitlement.NotApplicable>();
        _edition.Entitlement.Unlocks.Should().BeFalse();
    }

    [Fact]
    public void ContributesNothingToAnySlot()
    {
        foreach (var slot in Enum.GetValues<Slot>())
            _edition.Contributions(slot).Should().BeEmpty(slot.ToString());
    }

    // The free build has no extra purge modes for a zone, whatever the context.
    [Fact]
    public void NoPurgeModes_ForAZone()
    {
        var context = new SlotContext { ZoneId = "z1", ZoneName = "example.com" };
        _edition.Contributions(Slot.PurgeModes).Should().BeEmpty();
        context.ReportResult.Should().BeNull();
    }

    [Fact]
    public void AsksForNoExtraPermissions_AndKeepsTheAppsPriceText()
    {
        _edition.ExtraTokenPermissions().Should().BeEmpty();
        _edition.AboutPriceLabel().Should().BeNull();
        _edition.HandleActivation("anything").Should().BeFalse();
        _edition.HandleActivation("flarepurge://health").Should().BeFalse();
        _edition.HandleActivation("flarepurge://template/abc").Should().BeFalse();
        _edition.HandlePlatformActivation(new object()).Should().BeFalse();
    }
}
