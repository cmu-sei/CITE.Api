// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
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
    public async Task Owns_a_scoring_model_they_create_copy_or_upload()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{template.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(exported.Replace(template.Id.ToString(), Guid.NewGuid().ToString())));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var upload = new MultipartFormDataContent { { file, "ToUpload", "scoring-model.json" } };
        var client = await Developer();

        var made = new[]
        {
            await ReadAsync<ScoringModel>(await client.PostAsJsonAsync("api/scoringModels", new { description = "Mine", status = "Active", calculationEquation = "{sum}" }, Ct)),
            await ReadAsync<ScoringModel>(await client.PostAsync($"api/scoringModels/{template.Id}/copy", null, Ct)),
            await ReadAsync<ScoringModel>(await client.PostAsync("api/scoringModels/json", upload, Ct)),
        };

        Assert.DoesNotContain(template.Id, made.Select(x => x.Id));
        foreach (var model in made)
        {
            await AssertStatus(HttpStatusCode.OK, await client.GetAsync($"api/scoringModels/{model.Id}/memberships", Ct));
            await AssertStatus(HttpStatusCode.NoContent, await client.DeleteAsync($"api/scoringModels/{model.Id}", Ct));
        }
    }

    [Fact]
    public async Task Owns_an_evaluation_they_create_or_copy_and_its_scoring_model()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var client = await Developer();

        var created = await ReadAsync<Evaluation>(await client.PostAsJsonAsync("api/evaluations", new
        {
            id = Guid.NewGuid(),
            description = "Mine",
            status = "Active",
            scoringModelId = template.Id,
            situationTime = DateTime.UtcNow,
        }, Ct));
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
        await AssertStatus(HttpStatusCode.Forbidden, await client.DeleteAsync($"api/scoringModels/{template.Id}", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }
}
