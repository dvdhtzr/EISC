using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M2DataAccessTests
{
    [Theory]
    [InlineData("http://s3.amazonaws.com")]
    [InlineData("https://example.com")]
    [InlineData("http://blobs.example.com:9000")]
    [InlineData("http://blobs:9000/path")]
    public void Blob_adapter_rejects_unapproved_endpoints(
        string endpoint)
    {
        Assert.Throws<ArgumentException>(() =>
        {
            using var store = new LocalBlobStore(
                new Uri(endpoint), "test-key", "test-secret");
        });
    }

    [Fact]
    public void Blob_addresses_are_content_addressed()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");

        var address = LocalBlobStore.Describe(
            "originals", bytes);

        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            address.Sha256);

        Assert.Equal(3, address.LengthBytes);

        Assert.NotEqual(
            address.Sha256,
            LocalBlobStore.Describe(
                "originals",
                Encoding.UTF8.GetBytes("abd")).Sha256);
    }

    [Fact]
    public void Arbitrary_object_paths_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            LocalBlobStore.ValidateAddress(
                new BlobAddress("originals", "../secret", 10)));

        Assert.Throws<ArgumentException>(() =>
            LocalBlobStore.ValidateAddress(
                new BlobAddress("unapproved",
                    new string('0', 64), 10)));
    }

    [Fact]
    public void Database_adapter_rejects_remote_hosts()
    {
        Assert.Throws<ArgumentException>(() =>
            new ScopedEventRepository(
                "Host=example.com;Database=eisc",
                "AGY-A"));
    }

    [Fact]
    public async Task Invalid_agency_is_denied_before_database_access()
    {
        var repository = new ScopedEventRepository(
            "Host=127.0.0.1;Port=1;Database=offline",
            "AGY-A");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                new RepositoryIdentity(
                    "AGY-B", "OSC-001", "coordination"),
                "DEMO-001",
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Unapproved_purpose_is_denied_before_database_access()
    {
        var repository = new ScopedEventRepository(
            "Host=127.0.0.1;Port=1;Database=offline",
            "AGY-A");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => repository.ReadAsOfAsync(
                new RepositoryIdentity(
                    "AGY-A", "OSC-001", "unapproved"),
                "DEMO-001",
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Data_access_guards_are_in_migrations()
    {
        using var db = new EiscDbContext(
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(
                    "Host=127.0.0.1;Port=1;Database=offline")
                .Options,
            "AGY-A");

        var entity = db.Model.FindEntityType(
            typeof(EventRequestRow))!;

        Assert.NotNull(entity.GetQueryFilter());

        var sql = db.GetService<IMigrator>().GenerateScript();

        Assert.Contains("event_request", sql);
        Assert.Contains("eisc_runtime_event_time", sql);
        Assert.Contains("event_00_runtime_known_time", sql);
        Assert.Contains("synthetic_fixture", sql);
    }
}
