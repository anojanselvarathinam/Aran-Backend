using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Donations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

public sealed class DonationRepositoryTests : IDisposable
{
    private static readonly DateTime CreatedAtUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime UpdatedAtUtc = CreatedAtUtc.AddHours(1);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly DonationRepository _repository;
    private readonly Guid _donorId = Guid.NewGuid();
    private readonly Guid _otherDonorId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();

    public DonationRepositoryTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands)
            .Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_donorId), User(_otherDonorId), User(_adminId));
        _db.SaveChanges();
        _repository = new DonationRepository(_db);
    }

    [Fact]
    public async Task CreateAndRead_LoadsAggregateAndAppliesDonorAndStatusFilters()
    {
        var first = NewDonation(_donorId);
        var other = NewDonation(_otherDonorId);

        await _repository.CreateAsync(first);
        await _repository.CreateAsync(other);

        var loaded = await _repository.GetByIdAsync(first.Id);
        var mine = await _repository.GetByDonorUserIdAsync(_donorId);
        var pending = await _repository.GetForAdministrativeReviewAsync(DonationStatus.Pending);
        var accepted = await _repository.GetForAdministrativeReviewAsync(DonationStatus.Accepted);

        Assert.NotNull(loaded);
        Assert.Single(loaded.Items);
        Assert.Single(loaded.StatusHistory);
        Assert.Equal(_donorId, Assert.Single(mine).DonorUserId);
        Assert.Equal(2, pending.Count);
        Assert.Empty(accepted);
    }

    [Fact]
    public async Task UpdateAsync_ReplacesItemsPreservesHistoryAndRejectsStaleSameStatusUpdate()
    {
        var donation = NewDonation(_donorId);
        await _repository.CreateAsync(donation);
        var current = (await _repository.GetByIdAsync(donation.Id))!;
        var stale = (await _repository.GetByIdAsync(donation.Id))!;
        current.CreatedAtUtc = DateTime.SpecifyKind(current.CreatedAtUtc, DateTimeKind.Utc);
        stale.CreatedAtUtc = DateTime.SpecifyKind(stale.CreatedAtUtc, DateTimeKind.Utc);
        var oldHistoryId = Assert.Single(current.StatusHistory).Id;

        current.Items = [NewItem(current.Id, "Canned food")];
        current.StatusHistory.Clear(); // A caller cannot remove persisted history.
        current.UpdatedAtUtc = UpdatedAtUtc;
        await _repository.UpdateAsync(current, DonationStatus.Pending, CreatedAtUtc);

        stale.DonorName = "Stale overwrite";
        stale.UpdatedAtUtc = UpdatedAtUtc.AddMinutes(1);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            _repository.UpdateAsync(stale, DonationStatus.Pending, CreatedAtUtc));

        var saved = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal("Synthetic donor", saved.DonorName);
        Assert.Equal("Canned food", Assert.Single(saved.Items).Name);
        Assert.Equal(oldHistoryId, Assert.Single(saved.StatusHistory).Id);
        Assert.Equal(UpdatedAtUtc, saved.UpdatedAtUtc);
    }

    [Fact]
    public async Task UpdateAsync_RejectsOwnershipChangeWithoutPersistingTimestampOrFields()
    {
        var donation = NewDonation(_donorId);
        await _repository.CreateAsync(donation);
        var update = (await _repository.GetByIdAsync(donation.Id))!;
        update.CreatedAtUtc = DateTime.SpecifyKind(update.CreatedAtUtc, DateTimeKind.Utc);
        update.DonorUserId = _otherDonorId;
        update.DonorName = "Changed owner";
        update.UpdatedAtUtc = UpdatedAtUtc;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.UpdateAsync(update, DonationStatus.Pending, CreatedAtUtc));

        var saved = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal(_donorId, saved.DonorUserId);
        Assert.Equal("Synthetic donor", saved.DonorName);
        Assert.Equal(CreatedAtUtc, saved.UpdatedAtUtc);
    }

    [Fact]
    public async Task UpdateAsync_RejectsTimestampThatCollapsesAtPostgresMicrosecondPrecision()
    {
        var donation = NewDonation(_donorId);
        await _repository.CreateAsync(donation);
        var update = (await _repository.GetByIdAsync(donation.Id))!;
        update.CreatedAtUtc = DateTime.SpecifyKind(update.CreatedAtUtc, DateTimeKind.Utc);
        update.UpdatedAtUtc = CreatedAtUtc.AddTicks(1);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            _repository.UpdateAsync(update, DonationStatus.Pending, CreatedAtUtc));

        var saved = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal(CreatedAtUtc, saved.UpdatedAtUtc);
    }

    [Fact]
    public async Task SaveAdministrativeReviewAsync_AtomicallyChangesStatusAndAppendsHistory()
    {
        var donation = NewDonation(_donorId);
        await _repository.CreateAsync(donation);
        var review = (await _repository.GetByIdAsync(donation.Id))!;
        review.CreatedAtUtc = DateTime.SpecifyKind(review.CreatedAtUtc, DateTimeKind.Utc);
        review.Status = DonationStatus.Accepted;
        review.DonorName = "Must not be changed by a review write";
        review.UpdatedAtUtc = UpdatedAtUtc;
        review.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = review.Id, PreviousStatus = DonationStatus.Pending,
            NewStatus = DonationStatus.Accepted, ActorUserId = _adminId, TimestampUtc = UpdatedAtUtc
        });

        await _repository.SaveAdministrativeReviewAsync(review, DonationStatus.Pending, CreatedAtUtc);

        var saved = (await _repository.GetByIdAsync(donation.Id))!;
        Assert.Equal(DonationStatus.Accepted, saved.Status);
        Assert.Equal("Synthetic donor", saved.DonorName);
        Assert.Equal(2, saved.StatusHistory.Count);
        Assert.Contains(saved.StatusHistory, history => history.PreviousStatus == DonationStatus.Pending
            && history.NewStatus == DonationStatus.Accepted && history.ActorUserId == _adminId);
    }

    private static User User(Guid id) => new()
    {
        UserId = id,
        LoginIdentifier = $"{id:N}@example.test",
        NormalizedLoginIdentifier = $"{id:N}@example.test",
        AccountStatus = "active"
    };

    private static Donation NewDonation(Guid donorId)
    {
        var donation = new Donation
        {
            Id = Guid.NewGuid(), DonorUserId = donorId, DonorName = "Synthetic donor",
            DonorPhone = "+94770000000", DonorEmail = "donor@example.test",
            CollectionAddress = "Synthetic collection address", DeliveryMethod = DonationDeliveryMethod.SelfDelivery,
            Status = DonationStatus.Pending, CreatedAtUtc = CreatedAtUtc, UpdatedAtUtc = CreatedAtUtc
        };
        donation.Items.Add(NewItem(donation.Id, "Rice"));
        donation.StatusHistory.Add(new DonationStatusHistory
        {
            Id = Guid.NewGuid(), DonationId = donation.Id, PreviousStatus = null,
            NewStatus = DonationStatus.Pending, ActorUserId = donorId, TimestampUtc = CreatedAtUtc
        });
        return donation;
    }

    private static DonationItem NewItem(Guid donationId, string name) => new()
    {
        Id = Guid.NewGuid(), DonationId = donationId, Category = DonationCategory.Food,
        Name = name, Quantity = 2m, UnitOfMeasurement = "kg"
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
