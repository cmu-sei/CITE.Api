// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Security.Claims;
using Cite.Api.Data;
using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Authorization;
using Cite.Api.Infrastructure.EventHandlers;
using Cite.Api.Infrastructure.Options;
using Cite.Api.Services;
using Cite.Api.Tests.Support;
using Crucible.Common.EntityEvents.Events;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cite.Api.Tests.Services;

/// <summary>
/// <see cref="XApiService"/>'s statements, which the hosted application never builds because xAPI is off in
/// appsettings.json: the team on the "viewed" ones, read off a substitute queue, and the ones a new move stores.
/// </summary>
public class XApiServiceTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private readonly IXApiQueueService _queue = Substitute.For<IXApiQueueService>();

    /// <summary>The viewer's team in the viewed evaluation is named, not their team in another one.</summary>
    [Theory]
    [InlineData("Dashboard")]
    [InlineData("Scoresheet")]
    public async Task Viewed_names_the_viewers_team_in_the_evaluation(string page)
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(other.Team.Id, user.Id), TestData.TeamMembership(graph.Team.Id, user.Id));

        var statement = await View(page, graph, user);

        Assert.Equal(graph.Team.Id, statement.TeamId);
        Assert.Contains(graph.Team.Id.ToString(), statement.StatementJson);
    }

    /// <summary>A viewer on none of the evaluation's teams is still logged, with no team.</summary>
    [Theory]
    [InlineData("Dashboard")]
    [InlineData("Scoresheet")]
    public async Task Viewed_by_a_user_without_a_team_names_no_team(string page)
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user);

        Assert.Null((await View(page, graph, user)).TeamId);
    }

    /// <summary>
    /// Saving a move stores one initiated statement for each submission its entity event creates, through the
    /// real handler, submission service, xAPI service and queue.
    /// </summary>
    [Fact]
    public async Task Saving_a_move_queues_a_statement_for_each_submission_it_creates()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var admin = TestData.User(name: "Admin");
        var member = TestData.User(name: "Member");
        await Seed(admin, member, TestData.TeamMembership(graph.Team.Id, member.Id));

        await using var context = NewContext();
        await using var services = new ServiceCollection().AddScoped(_ => NewContext()).BuildServiceProvider();
        var queue = new XApiQueueService(context, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<XApiQueueService>.Instance);
        var principal = Principal(admin);
        var submissions = new SubmissionService(context, Substitute.For<ICiteAuthorizationService>(), principal,
            new DatabaseOptions(), Substitute.For<IMoveService>(),
            Service(context, principal, queue),
            NullLogger<SubmissionService>.Instance);
        var handler = new MoveCreatedSubmissionHandler(submissions, context);
        Mediator.Publish(Arg.Any<INotification>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.ArgAt<INotification>(0) is EntityCreated<MoveEntity> created ? handler.Handle(created, Ct) : Task.CompletedTask);

        context.Moves.Add(TestData.Move(graph.Evaluation.Id, 1, "Second Move"));
        await context.SaveChangesAsync(Ct);

        await using var verify = NewContext();
        var saved = await verify.Submissions.Select(s => "https://api.test/submission/" + s.Id).ToListAsync(Ct);
        var queued = await verify.XApiQueuedStatements.ToListAsync(Ct);
        Assert.Equal(3, saved.Count);
        Assert.Equal(saved.Order(), queued.Select(q => q.ActivityId).Order());
        Assert.All(queued, q => Assert.Equal(("https://w3id.org/xapi/dod-isd/verbs/initiated", XApiQueueStatus.Pending, null),
            (q.Verb, q.Status, q.TeamId)));
    }

    private async Task<XApiQueuedStatementEntity> View(string page, EvaluationGraph graph, UserEntity user)
    {
        XApiQueuedStatementEntity queued = null;
        await _queue.EnqueueAsync(Arg.Do<XApiQueuedStatementEntity>(x => queued = x), Arg.Any<CancellationToken>());
        await using var context = NewContext();
        var service = Service(context, Principal(user), _queue);
        Assert.True(page == "Dashboard"
            ? await service.EvaluationDashboardViewedAsync(graph.Evaluation.Id, Ct)
            : await service.EvaluationScoresheetViewedAsync(graph.Evaluation.Id, Ct));

        return queued;
    }

    private static ClaimsPrincipal Principal(UserEntity user) =>
        new ClaimsPrincipalBuilder().WithUserId(user.Id).WithClaim("iss", "https://issuer.test").Build();

    private static XApiService Service(CiteContext context, ClaimsPrincipal principal, IXApiQueueService queue) =>
        new(context, principal, AuthorizationHarness.FrameworkAuthorizationService,
            new XApiOptions
            {
                Enabled = true,
                Username = "user",
                IssuerUrl = "https://issuer.test",
                ApiUrl = "https://api.test/",
                UiUrl = "https://ui.test",
                EmailDomain = "",
                Platform = "CITE",
            },
            queue, NullLogger<XApiService>.Instance);
}
