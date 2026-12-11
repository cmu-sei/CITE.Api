// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Cite.Api.Data.Models;
using Cite.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cite.Api.Tests.Migrations;

/// <summary>
/// The <c>UpdateContentDeveloperRoleDescription</c> migration: it corrects the seeded Content Developer
/// description, but only where the row still has the old seeded text.
/// </summary>
/// <remarks>
/// Each test takes its own database back to the migration before, sets the description, then applies the
/// migration again.
/// </remarks>
public class UpdateContentDeveloperRoleDescriptionMigrationTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private const string OldDescription = "Can create and manage their own Evaluations and Scoring Models.";
    private const string NewDescription = "Can create, view, edit, and manage all Evaluations and Scoring Models.";

    [Fact]
    public async Task Up_replaces_the_old_seeded_description()
    {
        Assert.Equal(NewDescription, await Migrate(OldDescription));
    }

    [Fact]
    public async Task Up_keeps_a_description_an_administrator_changed()
    {
        Assert.Equal("Our own wording", await Migrate("Our own wording"));
    }

    /// <summary>The model's seed matches what the migration writes, so the next migration scaffolds no change.</summary>
    [Fact]
    public void The_seed_uses_the_new_description()
    {
        var seeded = Db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SystemRoleEntity))!.GetSeedData()
            .Single(x => (Guid)x[nameof(SystemRoleEntity.Id)] == SystemRoleEntityDefaults.ContentDeveloperRoleId);

        Assert.Equal(NewDescription, seeded[nameof(SystemRoleEntity.Description)]);
    }

    /// <summary>Re-applies the migration over a Content Developer row holding <paramref name="description"/>.</summary>
    private async Task<string> Migrate(string description)
    {
        var migrations = Db.Database.GetMigrations().ToList();
        var target = migrations.Single(x => x.EndsWith("_UpdateContentDeveloperRoleDescription"));
        var before = migrations[migrations.IndexOf(target) - 1];
        var migrator = Db.GetService<IMigrator>();

        await migrator.MigrateAsync(before, Ct);
        await Db.Database.ExecuteSqlAsync(
            $"UPDATE system_roles SET description = {description} WHERE id = {SystemRoleEntityDefaults.ContentDeveloperRoleId}", Ct);
        await migrator.MigrateAsync(target, Ct);

        return await ReadBack(db => db.SystemRoles.AsNoTracking()
            .Where(x => x.Id == SystemRoleEntityDefaults.ContentDeveloperRoleId)
            .Select(x => x.Description)
            .SingleAsync(Ct));
    }
}
