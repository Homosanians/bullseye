using System.Security.Cryptography;
using Bullseye.Control.Host.Sharing;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ShareLinkStoreTests
{
    private static async Task<(ControlHostFixture Host, ShareLinkStore Links, string CaseId)> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        CaseRecord made = host.Services.GetRequiredService<CaseStore>().Create("Broken gate", admin.Id, admin.Name);
        return (host, host.Services.GetRequiredService<ShareLinkStore>(), made.Id);
    }

    private static int Viewers(ShareLinkStore links, string caseId, string linkId) => links.ForCase(caseId).Single(view => view.Link.Id == linkId).Viewers;

    [Fact]
    public async Task Links_are_purged_thirty_days_after_they_expire()
    {
        (ControlHostFixture host, ShareLinkStore links, string caseId) = await StartAsync();
        await using ControlHostFixture _ = host;
        DateTimeOffset now = host.Time.GetUtcNow();
        ShareLinkRecord expired = links.Create(caseId, "u", now - TimeSpan.FromDays(32), now - TimeSpan.FromDays(31), 2);
        ShareLinkRecord recent = links.Create(caseId, "u", now - TimeSpan.FromDays(30), now - TimeSpan.FromDays(29), 2);
        ShareLinkRecord revoked = links.Create(caseId, "u", now - TimeSpan.FromDays(40), now + TimeSpan.FromDays(1), 2);
        ShareLinkRecord active = links.Create(caseId, "u", now, now + TimeSpan.FromDays(30), 2);
        Assert.True(links.Revoke(caseId, Convert.FromHexString(revoked.Id), now - TimeSpan.FromDays(31)));
        Assert.Equal(ViewerAdmission.Added, links.Admit(Convert.FromHexString(expired.Id), SHA256.HashData([1]), 2, now - TimeSpan.FromDays(31.5)));

        // The daily purge: links that ended more than thirty days ago go, with their devices.
        host.Services.GetRequiredService<ShareLinkPurge>().PurgeNow();

        Assert.Equal(new[] { recent.Id, active.Id }.Order(), links.ForCase(caseId).Select(view => view.Link.Id).Order());
        Assert.Null(links.Find(Convert.FromHexString(expired.Id)));
        Assert.Null(links.LatestExpiry(SHA256.HashData([1])));
        Assert.Contains("Old share links were purged: 2 removed", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_is_let_in_while_there_is_room_and_always_again_once_in()
    {
        (ControlHostFixture host, ShareLinkStore links, string caseId) = await StartAsync();
        await using ControlHostFixture _ = host;
        DateTimeOffset now = host.Time.GetUtcNow();
        ShareLinkRecord link = links.Create(caseId, "u", now, now.AddDays(1), 2);
        byte[] id = Convert.FromHexString(link.Id);

        Assert.Equal(ViewerAdmission.Added, links.Admit(id, SHA256.HashData([1]), 2, now));
        Assert.Equal(ViewerAdmission.Known, links.Admit(id, SHA256.HashData([1]), 2, now));
        Assert.Equal(ViewerAdmission.Added, links.Admit(id, SHA256.HashData([2]), 2, now));
        Assert.Equal(ViewerAdmission.Full, links.Admit(id, SHA256.HashData([3]), 2, now));
        Assert.Equal(ViewerAdmission.Known, links.Admit(id, SHA256.HashData([1]), 2, now.AddHours(1)));
        Assert.Equal(2, Viewers(links, caseId, link.Id));

        // A revoke is of the case's own link only, and keeps its first time.
        Assert.False(links.Revoke("another-case", id, now));
        Assert.True(links.Revoke(caseId, id, now.AddMinutes(1)));
        Assert.True(links.Revoke(caseId, id, now.AddMinutes(2)));
        ShareLinkRecord found = links.Find(id)!;
        Assert.Equal(now.AddMinutes(1), found.RevokedUtc);
        Assert.Equal("revoked", found.State(now));
    }

    [Fact]
    public async Task Many_new_devices_at_once_never_take_more_places_than_the_link_has()
    {
        (ControlHostFixture host, ShareLinkStore links, string caseId) = await StartAsync();
        await using ControlHostFixture _ = host;
        DateTimeOffset now = host.Time.GetUtcNow();
        ShareLinkRecord link = links.Create(caseId, "u", now, now.AddDays(1), 3);
        byte[] id = Convert.FromHexString(link.Id);

        ViewerAdmission[] answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Task.Run(() => links.Admit(id, SHA256.HashData([(byte)n]), 3, now))));

        Assert.Equal(3, answers.Count(answer => answer == ViewerAdmission.Added));
        Assert.Equal(3, Viewers(links, caseId, link.Id));
    }
}
