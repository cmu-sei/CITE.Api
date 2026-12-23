// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cite.Api.Tests.Migrations;

/// <summary>
/// The <c>LimitContentDeveloperRole</c> migration: it takes the permissions over other people's content away from
/// the seeded Content Developer role, but only where the role still has the old seeded permissions.
/// </summary>
/// <remarks>
/// Each test takes its own database to one side of the migration, sets the role, then crosses the migration.
/// </remarks>
public class LimitContentDeveloperRoleMigrationTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private static readonly SystemPermission[] Old = [SystemPermission.CreateScoringModels, SystemPermission.ViewScoringModels, SystemPermission.EditScoringModels, SystemPermission.ManageScoringModels, SystemPermission.CreateEvaluations, SystemPermission.ViewEvaluations, SystemPermission.EditEvaluations, SystemPermission.ManageEvaluations, SystemPermission.ExecuteEvaluations, SystemPermission.ObserveEvaluations, SystemPermission.ViewRoles, SystemPermission.ViewGroups];
    private static readonly SystemPermission[] New = [SystemPermission.CreateScoringModels, SystemPermission.ViewScoringModels, SystemPermission.CreateEvaluations, SystemPermission.ViewRoles, SystemPermission.ViewGroups];
    private static readonly SystemPermission[] Edited = [.. Old, SystemPermission.ManageUsers];

    /// <summary>The Roles page can store the same permissions in another order.</summary>
    [Fact]
    public async Task Up_limits_the_seeded_role()
    {
        Assert.Equal(New.Order(), await Cross([.. Old.Reverse()], revert: false));
    }

    [Fact]
    public async Task Up_keeps_a_role_an_administrator_added_to()
    {
        Assert.Equal(Edited.Order(), await Cross(Edited, revert: false));
    }

    [Fact]
    public async Task Up_keeps_a_role_an_administrator_removed_from()
    {
        Assert.Equal(Old.Skip(1).Order(), await Cross([.. Old.Skip(1)], revert: false));
    }

    /// <summary>An administrator can have limited or changed the role before the upgrade did, and a rollback must keep that.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Down_keeps_the_role_as_it_is(bool changedByAnAdministrator)
    {
        var permissions = changedByAnAdministrator ? Edited : New;

        Assert.Equal(permissions.Order(), await Cross(permissions, revert: true));
    }

    /// <summary>
    /// The creators of existing scoring models become their Owners. One who already has a membership keeps it,
    /// and a creator who is not a user is skipped.
    /// </summary>
    [Fact]
    public async Task Up_makes_the_creators_of_existing_scoring_models_their_owners()
    {
        var creator = TestData.User();
        var owned = TestData.ScoringModel("Owned");
        owned.CreatedBy = creator.Id;
        var shared = TestData.ScoringModel("Shared");
        shared.CreatedBy = creator.Id;
        var orphan = TestData.ScoringModel("Orphan");
        orphan.CreatedBy = Guid.NewGuid();
        var kept = new ScoringModelMembershipEntity(shared.Id, creator.Id, null) { RoleId = ScoringModelRoleEntityDefaults.ScoringModelObserverRoleId };

        await Cross(revert: false, async () =>
        {
            await Seed(creator);
            await Seed(owned, shared, orphan);
            await Seed(kept);
        });

        var memberships = await ReadBack(db => db.ScoringModelMemberships.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(ScoringModelRoleEntityDefaults.ScoringModelOwnerRoleId, Assert.Single(memberships, x => x.ScoringModelId == owned.Id && x.UserId == creator.Id).RoleId);
        Assert.Equal(ScoringModelRoleEntityDefaults.ScoringModelObserverRoleId, Assert.Single(memberships, x => x.ScoringModelId == shared.Id).RoleId);
        Assert.DoesNotContain(memberships, x => x.ScoringModelId == orphan.Id);
    }

    /// <summary>
    /// The creators of existing evaluations become their Owners, also where the roles and groups migration had made
    /// them an Observer or Advancer. Any other membership is kept, and other people's are not touched.
    /// </summary>
    [Fact]
    public async Task Up_makes_the_creators_of_existing_evaluations_their_owners()
    {
        var creator = TestData.User();
        var other = TestData.User();
        var model = TestData.ScoringModel();
        EvaluationEntity Made(string description, Guid by)
        {
            var evaluation = TestData.Evaluation(model.Id, description);
            evaluation.CreatedBy = by;
            return evaluation;
        }
        var owned = Made("Owned", creator.Id);
        var observed = Made("Observed", creator.Id);
        var advanced = Made("Advanced", creator.Id);
        var edited = Made("Edited", creator.Id);
        var orphan = Made("Orphan", Guid.NewGuid());

        await Cross(revert: false, async () =>
        {
            await Seed(creator, other);
            await Seed(model);
            await Seed(owned, observed, advanced, edited, orphan);
            await Seed(
                TestData.EvaluationMembership(observed.Id, creator.Id, EvaluationRoleDefaults.EvaluationObserverRoleId),
                TestData.EvaluationMembership(observed.Id, other.Id, EvaluationRoleDefaults.EvaluationObserverRoleId),
                TestData.EvaluationMembership(advanced.Id, creator.Id, EvaluationRoleDefaults.EvaluationAdvancerRoleId),
                TestData.EvaluationMembership(edited.Id, creator.Id, TestData.EvaluationRoles.Editor));
        });

        var memberships = await ReadBack(db => db.EvaluationMemberships.AsNoTracking().ToListAsync(Ct));
        Guid RoleOf(EvaluationEntity evaluation, UserEntity user) => Assert.Single(memberships, x => x.EvaluationId == evaluation.Id && x.UserId == user.Id).RoleId;
        Assert.Equal(TestData.EvaluationRoles.Owner, RoleOf(owned, creator));
        Assert.Equal(TestData.EvaluationRoles.Owner, RoleOf(observed, creator));
        Assert.Equal(TestData.EvaluationRoles.Owner, RoleOf(advanced, creator));
        Assert.Equal(EvaluationRoleDefaults.EvaluationObserverRoleId, RoleOf(observed, other));
        Assert.Equal(TestData.EvaluationRoles.Editor, RoleOf(edited, creator));
        Assert.DoesNotContain(memberships, x => x.EvaluationId == orphan.Id);
    }

    private async Task<IEnumerable<SystemPermission>> Cross(SystemPermission[] permissions, bool revert)
    {
        var stored = permissions.Select(x => (int)x).ToArray();
        await Cross(revert, () => Db.Database.ExecuteSqlAsync(
            $"UPDATE system_roles SET permissions = {stored} WHERE id = {SystemRoleEntityDefaults.ContentDeveloperRoleId}", Ct));

        return (await ReadBack(db => db.SystemRoles.AsNoTracking()
            .SingleAsync(x => x.Id == SystemRoleEntityDefaults.ContentDeveloperRoleId, Ct))).Permissions.Order();
    }

    /// <summary>Takes the database to one side of the migration, runs <paramref name="arrange"/>, and crosses it.</summary>
    private async Task Cross(bool revert, Func<Task> arrange)
    {
        var migrations = Db.Database.GetMigrations().ToList();
        var target = migrations.Single(x => x.EndsWith("_LimitContentDeveloperRole"));
        var before = migrations[migrations.IndexOf(target) - 1];
        var migrator = Db.GetService<IMigrator>();

        await migrator.MigrateAsync(revert ? target : before, Ct);
        await arrange();
        await migrator.MigrateAsync(revert ? before : target, Ct);
    }
}
