// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Net;
using System.Net.Http.Json;
using Cite.Api.Data.Models;
using Cite.Api.Tests.Support;
using Cite.Api.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Cite.Api.Tests.Controllers;

/// <summary>
/// The seeded Content Developer role: all of the user's own evaluations and scoring models. Of anyone else's, it
/// only views the scoring models, to make evaluations from.
/// </summary>
public class ContentDeveloperRoleTests(DatabaseFixture fixture, CiteAppFactory factory) : ApiTestBase(fixture, factory)
{
    private async Task<HttpClient> Developer() =>
        Client(await Actor().WithRole(SystemRoleEntityDefaults.ContentDeveloperRoleId).SeedAsync());

    /// <summary>However a scoring model is made, its maker is its Owner at once: each delete needs ManageScoringModel.</summary>
    [Fact]
    public async Task Owns_a_scoring_model_they_create_or_copy()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var client = await Developer();

        var made = new[]
        {
            await ReadAsync<ScoringModel>(await client.PostAsJsonAsync("api/scoringModels", new { description = "Mine", status = "Active", calculationEquation = "{sum}" }, Ct)),
            await ReadAsync<ScoringModel>(await client.PostAsync($"api/scoringModels/{template.Id}/copy", null, Ct)),
        };

        Assert.DoesNotContain(template.Id, made.Select(x => x.Id));
        foreach (var model in made)
        {
            await AssertStatus(HttpStatusCode.NoContent, await client.DeleteAsync($"api/scoringModels/{model.Id}", Ct));
        }
    }

    [Fact]
    public async Task Owns_an_evaluation_they_create_or_copy_and_its_scoring_model()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var client = await Developer();

        var created = await CreateEvaluation(client, template.Id);
        var copied = await ReadAsync<Evaluation>(await client.PostAsync($"api/evaluations/{created.Id}/copy", null, Ct));

        foreach (var evaluation in new[] { created, copied })
        {
            var owners = await ReadBack(db => db.ScoringModelMemberships.AsNoTracking().Where(x => x.ScoringModelId == evaluation.ScoringModelId).ToListAsync(Ct));
            Assert.Equal(ScoringModelRoleEntityDefaults.ScoringModelOwnerRoleId, Assert.Single(owners).RoleId);
            await AssertStatus(HttpStatusCode.NoContent, await client.DeleteAsync($"api/evaluations/{evaluation.Id}", Ct));
        }
    }

    [Fact]
    public async Task Only_views_the_scoring_models_of_anyone_elses()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var template = TestData.ScoringModel("Theirs");
        await Seed(template);
        var client = await Developer();

        await AssertStatus(HttpStatusCode.OK, await client.GetAsync($"api/scoringModels/{template.Id}", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.PutAsJsonAsync($"api/scoringModels/{template.Id}", new { id = template.Id, description = "Changed", status = "Active", calculationEquation = "{sum}" }, Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.DeleteAsync($"api/scoringModels/{template.Id}", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.GetAsync($"api/evaluations/{graph.Evaluation.Id}/teams", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    /// <summary>None of these evaluations has the caller on a team.</summary>
    [Fact]
    public async Task Lists_the_evaluations_they_created_and_the_ones_shared_with_them_or_their_group()
    {
        var template = TestData.ScoringModel("Template");
        var group = TestData.Group();
        await Seed(template);
        await Seed(group);
        var shared = await TestScenario.SeedEvaluationAsync(Db, Ct, "Shared");
        var groupShared = await TestScenario.SeedEvaluationAsync(Db, Ct, "Group");
        var joined = await TestScenario.SeedEvaluationAsync(Db, Ct, "Joined");
        await TestScenario.SeedEvaluationAsync(Db, Ct, "Theirs");
        await Seed(TestData.EvaluationMembership(groupShared.Evaluation.Id, null, TestData.EvaluationRoles.Viewer, group.Id));
        var client = Client(await Actor().WithRole(SystemRoleEntityDefaults.ContentDeveloperRoleId)
            .InGroup(group.Id)
            .OnEvaluation(shared.Evaluation.Id, TestData.EvaluationRoles.Editor)
            // a participant can't open the evaluation in Administration, so it isn't listed there
            .OnEvaluation(joined.Evaluation.Id, TestData.EvaluationRoles.Member)
            .SeedAsync());
        var mine = await CreateEvaluation(client, template.Id);

        var listed = await ReadAsync<List<Evaluation>>(await client.GetAsync("api/evaluations", Ct));

        Assert.Equal(new[] { mine.Id, shared.Evaluation.Id, groupShared.Evaluation.Id }.Order(), listed.Select(x => x.Id).Order());
    }

    [Fact]
    public async Task Opens_the_teams_and_users_of_their_own_evaluation_without_being_on_a_team()
    {
        var template = TestData.ScoringModel("Template");
        var teamType = TestData.TeamType();
        await Seed(template);
        await Seed(teamType);
        var client = await Developer();
        var evaluation = await CreateEvaluation(client, template.Id);
        var team = TestData.Team(evaluation.Id, teamType.Id);
        await Seed(team);

        foreach (var route in new[] { $"api/teams/{team.Id}", $"api/evaluations/{evaluation.Id}/users" })
        {
            await AssertStatus(HttpStatusCode.OK, await client.GetAsync(route, Ct));
            await AssertStatus(HttpStatusCode.Forbidden, await (await Developer()).GetAsync(route, Ct));
        }
    }

    /// <summary>Whoever can edit an evaluation can edit its scoring model, without a membership on the model.</summary>
    [Fact]
    public async Task Edits_the_scoring_model_of_an_evaluation_they_can_edit()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        async Task<HttpResponseMessage> AddCategoryAs(Guid evaluationRoleId)
        {
            var client = Client(await Actor().WithRole(SystemRoleEntityDefaults.ContentDeveloperRoleId).OnEvaluation(graph.Evaluation.Id, evaluationRoleId).SeedAsync());
            return await client.PostAsJsonAsync("api/scoringCategories", new { scoringModelId = graph.ScoringModel.Id, description = "Added", calculationEquation = "{sum}", displayOrder = 2 }, Ct);
        }

        await AssertStatus(HttpStatusCode.Created, await AddCategoryAs(TestData.EvaluationRoles.Owner));
        await AssertStatus(HttpStatusCode.Created, await AddCategoryAs(TestData.EvaluationRoles.Editor));
        await AssertStatus(HttpStatusCode.Forbidden, await AddCategoryAs(TestData.EvaluationRoles.Viewer));
    }

    [Fact]
    public async Task Can_be_deleted_after_creating_an_evaluation_and_a_scoring_model()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var actor = await Actor().WithRole(SystemRoleEntityDefaults.ContentDeveloperRoleId).SeedAsync();
        var evaluation = await CreateEvaluation(Client(actor), template.Id);

        await AssertStatus(HttpStatusCode.NoContent, await RootClient.DeleteAsync($"api/users/{actor.Id}", Ct));

        Assert.False(await ReadBack(db => db.EvaluationMemberships.AnyAsync(x => x.UserId == actor.Id, Ct)));
        Assert.False(await ReadBack(db => db.ScoringModelMemberships.AnyAsync(x => x.UserId == actor.Id, Ct)));
        Assert.True(await ReadBack(db => db.Evaluations.AnyAsync(x => x.Id == evaluation.Id, Ct)));
    }

    private async Task<Evaluation> CreateEvaluation(HttpClient client, Guid scoringModelId) =>
        await ReadAsync<Evaluation>(await client.PostAsJsonAsync("api/evaluations", new
        {
            id = Guid.NewGuid(),
            description = "Mine",
            status = "Active",
            scoringModelId,
            situationTime = DateTime.UtcNow,
        }, Ct));
}
