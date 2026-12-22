// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Cite.Api.Infrastructure.Mappings;
using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Authorization;
using Cite.Api.Infrastructure.Options;
using Cite.Api.Services;
using Cite.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Cite.Api.ViewModels;
using SubmissionComment = Cite.Api.ViewModels.SubmissionComment;

namespace Cite.Api.Tests.Services;

/// <summary>
/// <see cref="SubmissionService"/>'s xAPI statements for Scoresheet comments and submissions, which the hosted
/// application never builds because xAPI is off in appsettings.json. The xAPI service is a substitute this
/// test owns, reporting itself configured, and the statement is read off the call.
/// </summary>
public class SubmissionServiceTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private readonly IXApiService _xApi = Substitute.For<IXApiService>();
    private Uri _verb;
    private Dictionary<string, string> _activity;
    private List<Dictionary<string, string>> _grouping;
    private readonly List<(string Verb, string SubmissionId, string Name, Guid TeamId)> _statements = [];

    [Fact]
    public async Task AddCommentAsync_states_the_comment_as_the_result_on_its_scoring_option()
    {
        var (graph, submission, user) = await SeedUserSubmission();
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).AddCommentAsync(submission.Submission.Id,
            new SubmissionComment { Comment = "Saw lateral movement", SubmissionOptionId = submission.Option.Id }, Ct);

        Assert.Equal("https://w3id.org/xapi/dod-isd/verbs/stated", _verb.ToString());
        Assert.Equal((graph.Option.Id.ToString(), "scoringOption", "Saw lateral movement"),
            (_activity["id"], _activity["type"], _activity["result"]));
    }

    [Fact]
    public async Task UpdateCommentAsync_logs_the_edited_comment_as_the_result()
    {
        var (_, submission, user) = await SeedUserSubmission();
        var comment = TestData.SubmissionComment(submission.Option.Id, "First draft");
        await Seed(comment);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).UpdateCommentAsync(submission.Submission.Id, comment.Id,
            new UpdateSubmissionCommentRequest { Comment = "Revised" }, Ct);

        Assert.Equal("https://w3id.org/xapi/dod-isd/verbs/edited", _verb.ToString());
        Assert.Equal("Revised", _activity["result"]);
    }

    /// <summary>The comment is gone by the time the statement is built, so its text is read before the delete.</summary>
    [Fact]
    public async Task DeleteCommentAsync_logs_the_removed_comment_as_the_result()
    {
        var (_, submission, user) = await SeedUserSubmission();
        var comment = TestData.SubmissionComment(submission.Option.Id, "Remove me");
        await Seed(comment);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).DeleteCommentAsync(submission.Submission.Id, comment.Id, Ct);

        Assert.Equal("https://w3id.org/xapi/dod-isd/verbs/deleted", _verb.ToString());
        Assert.Equal("Remove me", _activity["result"]);
    }

    /// <summary>Selecting an option is not a comment, so its statement carries no result.</summary>
    [Fact]
    public async Task LogXApiAsync_for_an_option_without_a_response_carries_no_result()
    {
        var (_, submission, user) = await SeedUserSubmission();
        CaptureStatement();

        await using var context = NewContext();
        var option = submission.Option.ToSubmissionOption();
        await Service(context, user).LogXApiAsync(new Uri("https://w3id.org/xapi/dod-isd/verbs/edited"), null, option, Ct);

        Assert.False(_activity.ContainsKey("result"));
    }

    [Fact]
    public async Task LogCommentXApiAsync_sends_nothing_when_xapi_is_not_configured()
    {
        var (_, submission, user) = await SeedUserSubmission();
        _xApi.IsConfigured().Returns(false);

        await using var context = NewContext();
        var sent = await Service(context, user).LogCommentXApiAsync(
            new Uri("https://w3id.org/xapi/dod-isd/verbs/stated"), submission.Option.Id, "Unsent", Ct);

        Assert.False(sent);
        await _xApi.DidNotReceiveWithAnyArgs().CreateAsync(default, default, default, default, default, default, default, Ct);
    }

    /// <summary>A submission's activity is named by its scope (user, team or official) and its move.</summary>
    [Theory]
    [InlineData("User")]
    [InlineData("Team")]
    [InlineData("Official")]
    public async Task LogXApiAsync_names_a_submission_by_scope_and_move(string scope)
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(graph.Team.Id, user.Id));
        var submission = await TestScenario.SeedSubmissionAsync(Db, Ct, graph,
            teamId: scope == "Official" ? null : graph.Team.Id,
            userId: scope == "User" ? user.Id : null);
        CaptureStatement();

        await using var context = NewContext();
        var viewModel = submission.Submission.ToSubmission();
        await Service(context, user).LogXApiAsync(new Uri("https://w3id.org/xapi/dod-isd/verbs/submitted"), viewModel, null, Ct);

        Assert.Equal($"{scope} Submission — Move 0: {graph.Move.Description}", _activity["name"]);
        Assert.Equal("submission", _activity["type"]);
    }

    /// <summary>
    /// A submission is named and grouped by its own evaluation's move, not another evaluation's move with the
    /// same number (seeded first, so an unscoped lookup would find it).
    /// </summary>
    [Fact]
    public async Task LogXApiAsync_uses_the_submissions_own_evaluations_move()
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        await Seed(TestData.Move(other.Evaluation.Id, 2, "Other Evaluation's Move"));
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        await Seed(TestData.Move(graph.Evaluation.Id, 2, "This Evaluation's Move"));
        var (submission, user) = await SeedUserSubmissionAt(graph, 2);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).LogXApiAsync(new Uri("https://w3id.org/xapi/dod-isd/verbs/submitted"), submission, null, Ct);

        Assert.Equal("User Submission — Move 2: This Evaluation's Move", _activity["name"]);
        Assert.Equal("This Evaluation's Move", _grouping[0]["description"]);
    }

    /// <summary>
    /// A submission whose evaluation has no move at its move number is still logged, named and grouped by the
    /// move number alone, rather than borrowing another evaluation's move or failing.
    /// </summary>
    [Fact]
    public async Task LogXApiAsync_names_a_submission_by_move_number_when_its_evaluation_has_no_such_move()
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        await Seed(TestData.Move(other.Evaluation.Id, 2, "Other Evaluation's Move"));
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var (submission, user) = await SeedUserSubmissionAt(graph, 2);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, user).LogXApiAsync(new Uri("https://w3id.org/xapi/dod-isd/verbs/submitted"), submission, null, Ct);

        Assert.Equal("User Submission — Move 2", _activity["name"]);
        Assert.Equal("2", _grouping[0]["id"]);
        Assert.Equal("", _grouping[0]["description"]);
    }

    /// <summary>
    /// A caller on none of the evaluation's teams, such as an administrator, gets the change and a statement
    /// that names no team.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_by_a_caller_without_a_team_names_no_team()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var submission = await TestScenario.SeedSubmissionAsync(Db, Ct, graph, graph.Team.Id);
        var admin = TestData.User(name: "Admin");
        await Seed(admin);
        CaptureStatement();

        await using var context = NewContext();
        var updated = await Service(context, admin).UpdateAsync(submission.Submission.Id,
            new UpdateSubmissionRequest { Status = ItemStatus.Complete }, Ct);

        Assert.Equal(ItemStatus.Complete, updated.Status);
        var statement = Assert.Single(_statements);
        Assert.Equal((Verb("submitted"), submission.Submission.Id.ToString(), Guid.Empty),
            (statement.Verb, statement.SubmissionId, statement.TeamId));
    }

    /// <summary>The statement names the submission that was saved, not the id in the request.</summary>
    [Fact]
    public async Task CreateAsync_logs_the_saved_submission_as_initiated()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(graph.Team.Id, user.Id));
        CaptureStatement();

        await using var context = NewContext();
        var created = await Service(context, user).CreateAsync(new Cite.Api.ViewModels.Submission
        {
            Id = Guid.NewGuid(),
            EvaluationId = graph.Evaluation.Id,
            ScoringModelId = graph.ScoringModel.Id,
            TeamId = graph.Team.Id,
            UserId = user.Id,
        }, Ct);

        Assert.Equal((Verb("initiated"), created.Id.ToString(), "User Submission — Move 0: Test Move", graph.Team.Id),
            Assert.Single(_statements));
    }

    /// <summary>A new move's official, team and user submissions are each logged as initiated.</summary>
    [Fact]
    public async Task CreateMoveSubmissions_logs_each_submission_as_initiated()
    {
        var (graph, admin, _) = await SeedTeamAndAdmin();
        var move = TestData.Move(graph.Evaluation.Id, 1, "Second Move");
        await Seed(move);
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, admin).CreateMoveSubmissions(move, context, Ct);

        await AssertInitiated("Official Submission — Move 1: Second Move", "Team Submission — Move 1: Second Move",
            "User Submission — Move 1: Second Move");
    }

    /// <summary>A new team's submission for each move is logged as initiated.</summary>
    [Fact]
    public async Task CreateTeamSubmissions_logs_each_submission_as_initiated()
    {
        var (graph, admin, _) = await SeedTeamAndAdmin();
        await Seed(TestData.Move(graph.Evaluation.Id, 1, "Second Move"));
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, admin).CreateTeamSubmissions(graph.Team, context, Ct);

        await AssertInitiated("Team Submission — Move 0: Test Move", "Team Submission — Move 1: Second Move");
    }

    /// <summary>A new member's submission for each move is logged as initiated.</summary>
    [Fact]
    public async Task CreateUserSubmissions_logs_each_submission_as_initiated()
    {
        var (graph, admin, membership) = await SeedTeamAndAdmin();
        await Seed(TestData.Move(graph.Evaluation.Id, 1, "Second Move"));
        CaptureStatement();

        await using var context = NewContext();
        await Service(context, admin).CreateUserSubmissions(membership, context, Ct);

        await AssertInitiated("User Submission — Move 0: Test Move", "User Submission — Move 1: Second Move");
    }

    /// <summary>
    /// A statement that fails keeps neither a move's submissions from being created, nor the rest of them from
    /// being logged, and does not escape to stop the event's other handlers.
    /// </summary>
    [Fact]
    public async Task CreateMoveSubmissions_survives_a_statement_that_fails()
    {
        var (graph, admin, _) = await SeedTeamAndAdmin();
        var move = TestData.Move(graph.Evaluation.Id, 1, "Second Move");
        await Seed(move);
        _xApi.IsConfigured().Returns(true);
        _xApi.CreateAsync(default, default, default, default, default, default, default, Ct)
            .ReturnsForAnyArgs<bool>(_ => throw new InvalidOperationException("xAPI failed"));

        await using var context = NewContext();
        await Service(context, admin).CreateMoveSubmissions(move, context, Ct);

        await using var verify = NewContext();
        Assert.Equal(3, await verify.Submissions.CountAsync(s => s.EvaluationId == graph.Evaluation.Id, Ct));
        await _xApi.ReceivedWithAnyArgs(3).CreateAsync(default, default, default, default, default, default, default, Ct);
    }

    private static string Verb(string name) => "https://w3id.org/xapi/dod-isd/verbs/" + name;

    /// <summary>
    /// One initiated statement per saved submission, with these activity names in any order. The caller is on
    /// no team, so none names one.
    /// </summary>
    private async Task AssertInitiated(params string[] names)
    {
        await using var verify = NewContext();
        var saved = await verify.Submissions.Select(s => s.Id.ToString()).ToListAsync(Ct);
        Assert.Equal(saved.Order(), _statements.Select(s => s.SubmissionId).Order());
        Assert.Equal(names.Order(), _statements.Select(s => s.Name).Order());
        Assert.All(_statements, s => Assert.Equal((Verb("initiated"), Guid.Empty), (s.Verb, s.TeamId)));
    }

    private async Task<(EvaluationGraph Graph, UserEntity Admin, TeamMembershipEntity Membership)> SeedTeamAndAdmin()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var admin = TestData.User(name: "Admin");
        var member = TestData.User(name: "Member");
        var membership = TestData.TeamMembership(graph.Team.Id, member.Id);
        await Seed(admin, member, membership);
        return (graph, admin, membership);
    }

    private async Task<(Cite.Api.ViewModels.Submission Submission, UserEntity User)> SeedUserSubmissionAt(
        EvaluationGraph graph, int moveNumber)
    {
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(graph.Team.Id, user.Id));
        var submission = await TestScenario.SeedSubmissionAsync(Db, Ct, graph, graph.Team.Id, user.Id, moveNumber);
        return (submission.Submission.ToSubmission(), user);
    }

    private async Task<(EvaluationGraph Graph, SubmissionGraph Submission, UserEntity User)> SeedUserSubmission()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(graph.Team.Id, user.Id));
        var submission = await TestScenario.SeedSubmissionAsync(Db, Ct, graph, graph.Team.Id, user.Id);
        return (graph, submission, user);
    }

    private void CaptureStatement()
    {
        _xApi.IsConfigured().Returns(true);
        _xApi.CreateAsync(Arg.Do<Uri>(x => _verb = x), Arg.Do<Dictionary<string, string>>(x => _activity = x),
            Arg.Any<Dictionary<string, string>>(), Arg.Any<Dictionary<string, string>>(),
            Arg.Do<List<Dictionary<string, string>>>(x => _grouping = x), Arg.Any<Dictionary<string, string>>(), Arg.Any<Guid>(),
            Arg.Any<CancellationToken>()).Returns(call =>
            {
                var activity = call.ArgAt<Dictionary<string, string>>(1);
                _statements.Add((call.ArgAt<Uri>(0).ToString(), activity["id"], activity["name"], call.ArgAt<Guid>(6)));
                return true;
            });
    }

    private SubmissionService Service(Cite.Api.Data.CiteContext context, UserEntity user) =>
        new(context, Substitute.For<ICiteAuthorizationService>(),
            new ClaimsPrincipalBuilder().WithUserId(user.Id).Build(), new DatabaseOptions(),
            Substitute.For<IMoveService>(), _xApi, NullLogger<SubmissionService>.Instance);
}
