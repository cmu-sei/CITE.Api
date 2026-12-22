// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Options;
using Cite.Api.Services;
using Cite.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Cite.Api.Tests.Services;

/// <summary>
/// <see cref="ActionService"/>'s xAPI statement, which the hosted application never builds because xAPI is
/// off in appsettings.json. The xAPI service is a substitute this test owns, reporting itself configured,
/// and the statement is read off the call.
/// </summary>
public class ActionServiceTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private readonly IXApiService _xApi = Substitute.For<IXApiService>();
    private List<Dictionary<string, string>> _grouping;
    private Guid? _teamId;

    /// <summary>
    /// The statement's move grouping is the action's own evaluation's current move, not another evaluation's
    /// move with the same number (seeded first, so an unscoped lookup would find it).
    /// </summary>
    [Fact]
    public async Task SetIsCheckedAsync_groups_the_statement_under_its_own_evaluations_move()
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        await Seed(TestData.Move(other.Evaluation.Id, 3, "Other Evaluation's Move"));
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        graph.Evaluation.CurrentMoveNumber = 3;
        await Seed(TestData.Move(graph.Evaluation.Id, 3, "This Evaluation's Move"));
        var (user, action) = await SeedAction(graph);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).SetIsCheckedAsync(action.Id, true, Ct);

        var grouping = Assert.Single(_grouping);
        Assert.Equal("3", grouping["id"]);
        Assert.Equal("This Evaluation's Move", grouping["description"]);
    }

    /// <summary>
    /// An evaluation with no move at its current move number still logs the statement, grouped under the move
    /// number with no description, rather than borrowing another evaluation's move or failing.
    /// </summary>
    [Fact]
    public async Task SetIsCheckedAsync_groups_by_move_number_when_the_evaluation_has_no_such_move()
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        await Seed(TestData.Move(other.Evaluation.Id, 3, "Other Evaluation's Move"));
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        graph.Evaluation.CurrentMoveNumber = 3;
        var (user, action) = await SeedAction(graph);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).SetIsCheckedAsync(action.Id, true, Ct);

        var grouping = Assert.Single(_grouping);
        Assert.Equal("3", grouping["id"]);
        Assert.Equal("Move 3", grouping["name"]);
        Assert.Equal("", grouping["description"]);
    }

    /// <summary>
    /// A caller on none of the evaluation's teams, such as an administrator, gets the change and a statement
    /// that names no team.
    /// </summary>
    [Fact]
    public async Task SetIsCheckedAsync_by_a_caller_without_a_team_names_no_team()
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var caller = TestData.User(name: "Admin");
        var action = TestData.Action(graph.Evaluation.Id, graph.Team.Id);
        await Seed(caller, TestData.TeamMembership(other.Team.Id, caller.Id), action);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, caller).SetIsCheckedAsync(action.Id, true, Ct);

        Assert.Equal(Guid.Empty, _teamId);
        await using var verify = NewContext();
        Assert.True((await verify.Actions.SingleAsync(a => a.Id == action.Id, Ct)).IsChecked);
    }

    /// <summary>A caller on several of the evaluation's teams is logged under the one that owns the action.</summary>
    [Fact]
    public async Task SetIsCheckedAsync_by_a_caller_on_several_teams_names_the_actions_team()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var teams = Enumerable.Range(0, 3).Select(i => TestData.Team(graph.Evaluation.Id, graph.TeamType.Id, $"Team {i}")).ToList();
        await Seed([.. teams]);
        var caller = TestData.User(name: "Caller");
        await Seed([caller, .. teams.Select(t => TestData.TeamMembership(t.Id, caller.Id))]);
        CaptureStatement();

        foreach (var team in teams)
        {
            var action = TestData.Action(graph.Evaluation.Id, team.Id);
            await Seed(action);
            await using var context = NewContext();
            await Service(context, caller).SetIsCheckedAsync(action.Id, true, Ct);

            Assert.Equal(team.Id, _teamId);
        }
    }

    private async Task<(UserEntity User, ActionEntity Action)> SeedAction(EvaluationGraph graph)
    {
        var user = TestData.User();
        var action = TestData.Action(graph.Evaluation.Id, graph.Team.Id);
        await Seed(user, TestData.TeamMembership(graph.Team.Id, user.Id), action);
        return (user, action);
    }

    private void CaptureStatement()
    {
        _xApi.IsConfigured().Returns(true);
        _xApi.CreateAsync(Arg.Any<Uri>(), Arg.Any<Dictionary<string, string>>(), Arg.Any<Dictionary<string, string>>(),
            Arg.Any<Dictionary<string, string>>(), Arg.Do<List<Dictionary<string, string>>>(x => _grouping = x),
            Arg.Any<Dictionary<string, string>>(), Arg.Do<Guid>(x => _teamId = x), Arg.Any<CancellationToken>()).Returns(true);
    }

    private ActionService Service(Cite.Api.Data.CiteContext context, UserEntity user) =>
        new(context, AuthorizationHarness.FrameworkAuthorizationService,
            new ClaimsPrincipalBuilder().WithUserId(user.Id).Build(), _xApi, new DatabaseOptions());
}
