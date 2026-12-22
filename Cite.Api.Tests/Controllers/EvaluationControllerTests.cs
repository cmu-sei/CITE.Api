// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Hubs;
using Cite.Api.Tests.Support;
using Cite.Api.ViewModels;

namespace Cite.Api.Tests.Controllers;

/// <summary>
/// <c>EvaluationController</c>: each gate is a system permission or the matching evaluation permission on
/// the evaluation in the route.
/// </summary>
public class EvaluationControllerTests(DatabaseFixture fixture, CiteAppFactory factory) : ApiTestBase(fixture, factory)
{
    /// <summary>A request with no identity is answered with a 401; the anonymous client is the case under test.</summary>
    [Fact]
    public async Task GetAll_without_an_identity_is_unauthorized()
    {
        await AssertStatus(HttpStatusCode.Unauthorized, await Client().GetAsync("api/evaluations", Ct));
    }

    [Fact]
    public async Task GetAll_lists_every_evaluation_for_a_caller_holding_ViewEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        var evaluations = await ReadAsync<List<Evaluation>>(await Client(actor).GetAsync("api/evaluations", Ct));

        Assert.Contains(evaluations, x => x.Id == graph.Evaluation.Id);
    }

    /// <summary>Without ViewEvaluations the list holds the evaluations the caller created, and not those it is a member of.</summary>
    [Fact]
    public async Task GetAll_lists_only_the_evaluations_the_caller_created_for_a_caller_holding_ViewEvaluation_on_one()
    {
        var actorId = Guid.NewGuid();
        var member = await Seed("Member Of");
        var created = await TestScenario.SeedEvaluationAsync(Db, Ct, "Created By", createdBy: actorId);
        var actor = await Actor().WithId(actorId).OnEvaluation(member.Evaluation.Id, permissions: [EvaluationPermission.ViewEvaluation]).SeedAsync();

        var evaluations = await ReadAsync<List<Evaluation>>(await Client(actor).GetAsync("api/evaluations", Ct));

        Assert.Equal([created.Evaluation.Id], evaluations.Select(x => x.Id));
    }

    [Fact]
    public async Task GetAll_answers_an_empty_list_when_a_caller_without_ViewEvaluations_names_another_user()
    {
        await TestScenario.SeedEvaluationAsync(Db, Ct, createdBy: Root.Id);
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        var evaluations = await ReadAsync<List<Evaluation>>(await Client(actor).GetAsync($"api/evaluations?userId={Root.Id}", Ct));

        Assert.Empty(evaluations);
    }

    /// <summary>The scoringModelId filter compares the scoring model id with each evaluation's creator.</summary>
    [Fact]
    public async Task GetAll_filtered_by_scoring_model_omits_the_evaluation_scored_by_that_model()
    {
        var graph = await Seed();

        var evaluations = await ReadAsync<List<Evaluation>>(
            await RootClient.GetAsync($"api/evaluations?scoringModelId={graph.ScoringModel.Id}", Ct));

        Assert.DoesNotContain(evaluations, x => x.Id == graph.Evaluation.Id);
    }

    [Fact]
    public async Task GetAll_filtered_by_description_lists_the_matching_evaluations()
    {
        var match = await Seed("Findable Exercise");
        var other = await Seed("Other Exercise");

        var evaluations = await ReadAsync<List<Evaluation>>(await RootClient.GetAsync("api/evaluations?description=Findable", Ct));

        Assert.Contains(evaluations, x => x.Id == match.Evaluation.Id);
        Assert.DoesNotContain(evaluations, x => x.Id == other.Evaluation.Id);
    }

    [Fact]
    public async Task GetMine_lists_the_active_evaluations_of_the_callers_teams()
    {
        var active = await Seed("Active One");
        var archived = await Seed("Archived One");
        archived.Evaluation.Status = ItemStatus.Archived;
        await Db.SaveChangesAsync(Ct);
        var actor = await Actor().OnTeam(active.Team.Id).OnTeam(archived.Team.Id).SeedAsync();

        var evaluations = await ReadAsync<List<Evaluation>>(await Client(actor).GetAsync("api/my-evaluations", Ct));

        Assert.Equal([active.Evaluation.Id], evaluations.Select(x => x.Id));
    }

    [Fact]
    public async Task GetMine_omits_an_evaluation_the_caller_holds_a_membership_on_but_no_team_in()
    {
        var actor = await Actor().OnNewEvaluation(EvaluationPermission.ViewEvaluation).SeedAsync();

        var evaluations = await ReadAsync<List<Evaluation>>(await Client(actor).GetAsync("api/my-evaluations", Ct));

        Assert.Empty(evaluations);
    }

    [Fact]
    public async Task Get_returns_the_evaluation_with_the_callers_permissions_to_a_caller_holding_ViewEvaluation_on_it()
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ViewEvaluation, EvaluationPermission.ObserveEvaluation]).SeedAsync();

        var evaluation = await ReadAsync<Evaluation>(await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        Assert.Equal(graph.Team.Id, Assert.Single(evaluation.Teams).Id);
        Assert.Equal(["ObserveEvaluation", "ViewEvaluation"], evaluation.EvaluationPermissions.Order());
    }

    [Fact]
    public async Task Get_returns_the_evaluation_to_a_member_of_a_group_holding_ViewEvaluation_on_it()
    {
        var graph = await Seed();
        var group = TestData.Group();
        var role = TestData.EvaluationRole(EvaluationPermission.ViewEvaluation);
        await Seed(group, role, TestData.EvaluationMembership(graph.Evaluation.Id, null, role.Id, group.Id));
        var actor = await Actor().InGroup(group.Id).SeedAsync();

        var evaluation = await ReadAsync<Evaluation>(await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        Assert.Equal(["ViewEvaluation"], evaluation.EvaluationPermissions);
    }

    [Fact]
    public async Task Get_is_forbidden_for_a_member_of_a_group_holding_ViewEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed();
        var other = await Seed("Other");
        var group = TestData.Group();
        var role = TestData.EvaluationRole(EvaluationPermission.ViewEvaluation);
        await Seed(group, role, TestData.EvaluationMembership(other.Evaluation.Id, null, role.Id, group.Id));
        var actor = await Actor().InGroup(group.Id).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Get_returns_the_evaluation_to_a_caller_holding_ViewEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_for_a_caller_holding_only_EditEvaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.EditEvaluation]).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_for_a_caller_holding_only_ObserveEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_for_a_caller_holding_ViewEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnNewEvaluation(EvaluationPermission.ViewEvaluation).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    /// <summary>A team member who holds no evaluation membership cannot read the evaluation itself.</summary>
    [Fact]
    public async Task Get_is_forbidden_for_a_caller_holding_only_ViewTeam_on_one_of_its_teams()
    {
        var graph = await Seed();
        var actor = await Actor().OnTeam(graph.Team.Id, permissions: [TeamPermission.ViewTeam]).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Create_copies_the_scoring_model_adds_a_default_move_and_makes_the_creator_owner()
    {
        var template = TestData.ScoringModel("Template");
        var category = TestData.ScoringCategory(template.Id);
        await Seed(template, category, TestData.ScoringOption(category.Id));
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations, SystemPermission.ViewScoringModels).SeedAsync();
        var id = Guid.NewGuid();

        var response = await Client(actor).PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct);

        await AssertStatus(HttpStatusCode.Created, response);
        await using var context = NewContext();
        var stored = await context.Evaluations.Include(x => x.ScoringModel).ThenInclude(x => x.ScoringCategories).Include(x => x.Moves).SingleAsync(x => x.Id == id, Ct);
        Assert.NotEqual(template.Id, stored.ScoringModelId);
        Assert.Equal(id, stored.ScoringModel.EvaluationId);
        Assert.Single(stored.ScoringModel.ScoringCategories);
        Assert.Equal(0, Assert.Single(stored.Moves).MoveNumber);
        var owner = await context.EvaluationMemberships.SingleAsync(x => x.EvaluationId == id, Ct);
        Assert.Equal((actor.Id, TestData.EvaluationRoles.Owner), (owner.UserId.Value, owner.RoleId));
    }

    [Fact]
    public async Task Create_copies_a_template_for_a_caller_holding_CreateEvaluations_and_ViewScoringModel_on_it()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations).OnScoringModel(template.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await Client(actor).PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct));
    }

    /// <summary>The caller could otherwise copy any scoring model, and read its calculations from the copy.</summary>
    [Fact]
    public async Task Create_is_forbidden_on_a_template_the_caller_cannot_view_and_stores_nothing()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations).OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();
        var id = Guid.NewGuid();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct));

        await using var context = NewContext();
        Assert.False(await context.Evaluations.AnyAsync(x => x.Id == id, Ct));
        Assert.Equal(2, await context.ScoringModels.CountAsync(Ct));
    }

    [Fact]
    public async Task Create_is_forbidden_on_another_evaluations_scoring_model_for_a_caller_holding_only_CreateEvaluations()
    {
        var graph = await Seed("Victim");
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PostAsJsonAsync("api/evaluations", NewEvaluation(Guid.NewGuid(), graph.ScoringModel.Id), Ct));
    }

    [Fact]
    public async Task Create_gives_the_evaluations_scoring_model_the_templates_severity_levels()
    {
        var template = TestData.ScoringModel("Template");
        template.SeverityLevels = [new() { Name = "Calm", MinimumScore = 0, Color = "#FFFFFF", Description = "Quiet" }];
        await Seed(template);
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await RootClient.PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct));

        await using var context = NewContext();
        var stored = await context.Evaluations.Include(x => x.ScoringModel).SingleAsync(x => x.Id == id, Ct);
        var level = Assert.Single(stored.ScoringModel.SeverityLevels);
        Assert.Equal(("Calm", "#FFFFFF", "Quiet"), (level.Name, level.Color, level.Description));
    }

    /// <summary>A template saved before the embedded URL was checked is not copied onto a new evaluation.</summary>
    [Fact]
    public async Task Create_refuses_a_template_with_a_javascript_embedded_url_and_stores_nothing()
    {
        var template = TestData.ScoringModel("Template");
        template.RightSideEmbeddedUrl = "javascript:alert(document.domain)";
        var category = TestData.ScoringCategory(template.Id);
        await Seed(template, category, TestData.ScoringOption(category.Id));
        var before = await RowCounts();

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsJsonAsync("api/evaluations", NewEvaluation(Guid.NewGuid(), template.Id), Ct));

        Assert.Equal($"The evaluation \"New Evaluation\" can't be created from the scoring model \"Template\" ({template.Id}): {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.EditTheScoringModel}", error.Title);
        Assert.Equal(before, await RowCounts());
    }

    /// <summary>A create body may nest a whole scoring model, which is stored as sent, so its URL is checked too.</summary>
    [Fact]
    public async Task Create_refuses_a_nested_scoring_model_with_a_javascript_embedded_url()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var id = Guid.NewGuid();

        var response = await RootClient.PostAsJsonAsync("api/evaluations", new
        {
            id,
            description = "New Evaluation",
            status = "Active",
            scoringModelId = template.Id,
            situationTime = TestData.DefaultDateCreated,
            scoringModel = new { id = Guid.NewGuid(), description = "Nested", status = "Active", rightSideEmbeddedUrl = "javascript:alert(document.domain)" },
        }, Ct);

        await AssertStatus(HttpStatusCode.BadRequest, response);
        await using var context = NewContext();
        Assert.False(await context.Evaluations.AnyAsync(x => x.Id == id, Ct));
        Assert.Equal([template.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Copy_refuses_an_evaluation_whose_scoring_model_has_a_javascript_embedded_url_and_stores_nothing()
    {
        var graph = await Seed("Source");
        await using (var arrange = NewContext())
        {
            await arrange.ScoringModels.Where(x => x.Id == graph.ScoringModel.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RightSideEmbeddedUrl, "javascript:alert(document.domain)"), Ct);
        }
        var before = await RowCounts();

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        Assert.Equal($"The evaluation \"Source\" ({graph.Evaluation.Id}) can't be copied with its scoring model \"{graph.ScoringModel.Description}\" ({graph.ScoringModel.Id}): {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.EditTheScoringModel}", error.Title);
        Assert.Equal(before, await RowCounts());
    }

    [Fact]
    public async Task Create_broadcasts_the_new_evaluation_to_its_group()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await RootClient.PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct));

        var broadcast = Assert.Single(Factory.Hub<MainHub>().ToGroup(id), x => x.Method == MainHubMethods.EvaluationCreated);
        Assert.Equal(id, Assert.IsType<Evaluation>(broadcast.Arguments[0]).Id);
    }

    [Fact]
    public async Task Create_is_forbidden_for_a_caller_holding_only_EditEvaluations()
    {
        var template = TestData.ScoringModel("Template");
        await Seed(template);
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditEvaluations).SeedAsync();
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsJsonAsync("api/evaluations", NewEvaluation(id, template.Id), Ct));

        await using var context = NewContext();
        Assert.False(await context.Evaluations.AnyAsync(x => x.Id == id, Ct));
    }

    [Fact]
    public async Task Create_answers_an_unknown_scoring_model_with_not_found()
    {
        var error = await AssertApiError(HttpStatusCode.NotFound,
            await RootClient.PostAsJsonAsync("api/evaluations", NewEvaluation(Guid.NewGuid(), Guid.NewGuid()), Ct));

        Assert.StartsWith("ScoringModel not found", error.Title);
    }

    [Fact]
    public async Task Copy_creates_an_evaluation_with_copied_teams_and_moves_for_a_caller_holding_CreateEvaluations_and_ViewEvaluation_on_it()
    {
        var graph = await Seed("Source");
        var actor = await Actor().WithName("Copier").WithSystemPermissions(SystemPermission.CreateEvaluations)
            .OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ViewEvaluation]).SeedAsync();

        var copy = await ReadAsync<Evaluation>(await Client(actor).PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        Assert.Equal("Source - Copier", copy.Description);
        await using var context = NewContext();
        var stored = await context.Evaluations.Include(x => x.Teams).Include(x => x.Moves).Include(x => x.ScoringModel).SingleAsync(x => x.Id == copy.Id, Ct);
        Assert.NotEqual(graph.Team.Id, Assert.Single(stored.Teams).Id);
        Assert.Single(stored.Moves);
        Assert.Equal(copy.Id, stored.ScoringModel.EvaluationId);
    }

    [Fact]
    public async Task Copy_gives_the_copied_scoring_model_the_severity_levels()
    {
        var graph = await Seed("Source");
        await using (var context = NewContext())
        {
            var model = await context.ScoringModels.SingleAsync(x => x.Id == graph.ScoringModel.Id, Ct);
            model.SeverityLevels = [new() { Name = "Calm", MinimumScore = 0, Color = "#FFFFFF" }, new() { Name = "Storm", MinimumScore = 60, Color = "#000000" }];
            await context.SaveChangesAsync(Ct);
        }

        var copy = await ReadAsync<Evaluation>(await RootClient.PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        await using var check = NewContext();
        var stored = await check.Evaluations.Include(x => x.ScoringModel).SingleAsync(x => x.Id == copy.Id, Ct);
        Assert.NotEqual(graph.ScoringModel.Id, stored.ScoringModel.Id);
        Assert.Equal([("Calm", 0.0), ("Storm", 60.0)], stored.ScoringModel.SeverityLevels.Select(x => (x.Name, x.MinimumScore)));
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_CreateEvaluations_and_ViewEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations).OnNewEvaluation(EvaluationPermission.ViewEvaluation).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));
    }

    [Fact]
    public async Task Copy_creates_an_evaluation_for_a_caller_holding_CreateEvaluations_and_ViewEvaluations()
    {
        var graph = await Seed("Source");
        var actor = await Actor().WithName("Copier").WithSystemPermissions(SystemPermission.CreateEvaluations, SystemPermission.ViewEvaluations).SeedAsync();

        var copy = await ReadAsync<Evaluation>(await Client(actor).PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        Assert.Equal("Source - Copier", copy.Description);
        await using var context = NewContext();
        Assert.True(await context.Evaluations.AnyAsync(x => x.Id == copy.Id, Ct));
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_CreateEvaluations_and_ObserveEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations, SystemPermission.ObserveEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        await using var context = NewContext();
        Assert.Equal(1, await context.Evaluations.CountAsync(Ct));
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_only_ViewEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/evaluations/{graph.Evaluation.Id}/copy", null, Ct));

        await using var context = NewContext();
        Assert.Equal(1, await context.Evaluations.CountAsync(Ct));
    }

    [Fact]
    public async Task Update_changes_the_description_for_a_caller_holding_EditEvaluation_on_it()
    {
        var graph = await Seed("Before");
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.EditEvaluation]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Equal("After", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).Description);
    }

    /// <summary>The body points the evaluation at another evaluation's live scoring model; the stored model is kept.</summary>
    [Fact]
    public async Task Update_keeps_the_scoring_model_whatever_the_body_sends()
    {
        var graph = await Seed("Mine");
        var other = await Seed("Other");
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.EditEvaluation]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After") with { ScoringModelId = other.ScoringModel.Id }, Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Equal(graph.ScoringModel.Id, (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).ScoringModelId);
    }

    [Fact]
    public async Task Update_broadcasts_the_change_to_the_evaluation_group()
    {
        var graph = await Seed("Before");

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct));

        var broadcast = Assert.Single(Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id), x => x.Method == MainHubMethods.EvaluationUpdated);
        Assert.Equal("After", Assert.IsType<Evaluation>(broadcast.Arguments[0]).Description);
        Assert.Contains("description", Assert.IsType<string[]>(broadcast.Arguments[1]));
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_only_ViewEvaluation()
    {
        var graph = await Seed("Before");
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ViewEvaluation]).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct));

        await using var context = NewContext();
        Assert.Equal("Before", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).Description);
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_EditEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed("Before");
        var actor = await Actor().OnNewEvaluation(EvaluationPermission.EditEvaluation).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct));
    }

    [Fact]
    public async Task Update_changes_the_description_for_a_caller_holding_EditEvaluations()
    {
        var graph = await Seed("Before");
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct));

        await using var context = NewContext();
        Assert.Equal("After", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).Description);
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_only_ViewEvaluations()
    {
        var graph = await Seed("Before");
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", Body(graph.Evaluation, "After"), Ct));

        await using var context = NewContext();
        Assert.Equal("Before", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).Description);
    }

    /// <summary>Activating an evaluation with a user on two of its teams is refused with a 500.</summary>
    [Fact]
    public async Task Update_answers_activating_with_a_user_on_two_teams_with_a_server_error()
    {
        var graph = await Seed();
        graph.Evaluation.Status = ItemStatus.Pending;
        var secondTeam = TestData.Team(graph.Evaluation.Id, graph.TeamType.Id, "Second Team");
        var user = TestData.User(name: "Doubled");
        await Seed(secondTeam, user, TestData.TeamMembership(graph.Team.Id, user.Id), TestData.TeamMembership(secondTeam.Id, user.Id));
        var body = Body(graph.Evaluation, graph.Evaluation.Description) with { Status = "Active" };

        var response = await RootClient.PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}", body, Ct);

        var error = await AssertApiError(HttpStatusCode.InternalServerError, response);
        Assert.Contains("User Doubled is on team", error.Detail);
    }

    [Fact]
    public async Task Update_answers_an_unknown_evaluation_with_not_found()
    {
        var graph = await Seed();
        var id = Guid.NewGuid();

        await AssertApiError(HttpStatusCode.NotFound, await RootClient.PutAsJsonAsync($"api/evaluations/{id}", Body(graph.Evaluation, "Nobody") with { Id = id }, Ct));
    }

    [Theory]
    [InlineData(EvaluationPermission.EditEvaluation)]
    [InlineData(EvaluationPermission.ExecuteEvaluation)]
    public async Task UpdateSituation_stores_the_situation_for_a_caller_holding_an_evaluation_permission_on_it(EvaluationPermission permission)
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [permission]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}/situation",
            new { situationTime = TestData.DefaultDateCreated.AddDays(1), situationDescription = "Escalating" }, Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Equal("Escalating", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).SituationDescription);
    }

    [Fact]
    public async Task UpdateSituation_is_forbidden_for_a_caller_holding_only_ObserveEvaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ObserveEvaluation]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}/situation",
            new { situationTime = TestData.DefaultDateCreated, situationDescription = "Escalating" }, Ct);

        await AssertStatus(HttpStatusCode.Forbidden, response);
        await using var context = NewContext();
        Assert.Null((await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).SituationDescription);
    }

    [Theory]
    [InlineData(SystemPermission.EditEvaluations)]
    [InlineData(SystemPermission.ExecuteEvaluations)]
    public async Task UpdateSituation_stores_the_situation_for_a_caller_holding_a_system_permission(SystemPermission permission)
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(permission).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}/situation",
            new { situationTime = TestData.DefaultDateCreated.AddDays(1), situationDescription = "Escalating" }, Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Equal("Escalating", (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).SituationDescription);
    }

    [Fact]
    public async Task UpdateSituation_is_forbidden_for_a_caller_holding_only_ObserveEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/evaluations/{graph.Evaluation.Id}/situation",
            new { situationTime = TestData.DefaultDateCreated, situationDescription = "Escalating" }, Ct);

        await AssertStatus(HttpStatusCode.Forbidden, response);
        await using var context = NewContext();
        Assert.Null((await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).SituationDescription);
    }

    [Theory]
    [InlineData(EvaluationPermission.EditEvaluation)]
    [InlineData(EvaluationPermission.ExecuteEvaluation)]
    public async Task SetCurrentMove_moves_the_evaluation_and_takes_the_move_situation_for_a_caller_holding_an_evaluation_permission_on_it(EvaluationPermission permission)
    {
        var graph = await Seed();
        var move = TestData.Move(graph.Evaluation.Id, 1);
        move.SituationDescription = "Move One Situation";
        await Seed(move);
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [permission]).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));

        await using var context = NewContext();
        var stored = await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct);
        Assert.Equal((1, "Move One Situation"), (stored.CurrentMoveNumber, stored.SituationDescription));
    }

    /// <summary>Teams see moves up to the current one, so a move that becomes current is sent to the teams' move group, and only there.</summary>
    [Fact]
    public async Task SetCurrentMove_sends_the_move_that_becomes_current_to_the_teams_move_group()
    {
        var graph = await Seed();
        var move = TestData.Move(graph.Evaluation.Id, 1);
        await Seed(move);

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));

        Assert.Contains(Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id + MainHub.CURRENT_MOVES_POSTFIX), x => x.Method == MainHubMethods.MoveUpdated && ((Move)x.Arguments[0]).Id == move.Id);
        Assert.DoesNotContain(Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id), x => x.Method == MainHubMethods.MoveUpdated);
        Assert.DoesNotContain(Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id + MainHub.ALL_MOVES_POSTFIX), x => x.Method == MainHubMethods.MoveUpdated);
    }

    /// <summary>Setting the current move back withdraws the moves after it from the teams, which can no longer read them.</summary>
    [Fact]
    public async Task SetCurrentMove_back_withdraws_the_later_moves_from_the_teams_move_group()
    {
        var graph = await Seed();
        var move = TestData.Move(graph.Evaluation.Id, 1);
        await Seed(move);
        graph.Evaluation.CurrentMoveNumber = 1;
        await Db.SaveChangesAsync(Ct);

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/0", null, Ct));

        var teams = Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id + MainHub.CURRENT_MOVES_POSTFIX);
        Assert.Contains(teams, x => x.Method == MainHubMethods.MoveDeleted && (Guid)x.Arguments[0] == move.Id);
        Assert.DoesNotContain(teams, x => x.Method == MainHubMethods.MoveUpdated && ((Move)x.Arguments[0]).Id == move.Id);
    }

    [Fact]
    public async Task SetCurrentMove_is_forbidden_for_a_caller_holding_only_ObserveEvaluation()
    {
        var graph = await Seed();
        await Seed(TestData.Move(graph.Evaluation.Id, 1));
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ObserveEvaluation]).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));

        await using var context = NewContext();
        Assert.Equal(0, (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).CurrentMoveNumber);
    }

    [Theory]
    [InlineData(SystemPermission.EditEvaluations)]
    [InlineData(SystemPermission.ExecuteEvaluations)]
    public async Task SetCurrentMove_moves_the_evaluation_and_takes_the_move_situation_for_a_caller_holding_a_system_permission(SystemPermission permission)
    {
        var graph = await Seed();
        var move = TestData.Move(graph.Evaluation.Id, 1);
        move.SituationDescription = "Move One Situation";
        await Seed(move);
        var actor = await Actor().WithSystemPermissions(permission).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));

        await using var context = NewContext();
        var stored = await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct);
        Assert.Equal((1, "Move One Situation"), (stored.CurrentMoveNumber, stored.SituationDescription));
    }

    [Fact]
    public async Task SetCurrentMove_is_forbidden_for_a_caller_holding_only_ObserveEvaluations()
    {
        var graph = await Seed();
        await Seed(TestData.Move(graph.Evaluation.Id, 1));
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/1", null, Ct));

        await using var context = NewContext();
        Assert.Equal(0, (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).CurrentMoveNumber);
    }

    [Fact]
    public async Task SetCurrentMove_answers_a_move_the_evaluation_does_not_have_with_not_found()
    {
        var graph = await Seed();

        var error = await AssertApiError(HttpStatusCode.NotFound, await RootClient.PutAsync($"api/evaluations/{graph.Evaluation.Id}/move/7", null, Ct));

        Assert.Equal("Move not found", error.Title);
    }

    [Fact]
    public async Task Delete_removes_the_evaluation_and_its_scoring_model_copy_for_a_caller_holding_ManageEvaluation_on_it()
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ManageEvaluation]).SeedAsync();

        await AssertStatus(HttpStatusCode.NoContent, await Client(actor).DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        await using var context = NewContext();
        Assert.False(await context.Evaluations.AnyAsync(x => x.Id == graph.Evaluation.Id, Ct));
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == graph.ScoringModel.Id, Ct));
    }

    [Fact]
    public async Task Delete_broadcasts_the_id_to_the_evaluation_group()
    {
        var graph = await Seed();

        await AssertStatus(HttpStatusCode.NoContent, await RootClient.DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        var broadcast = Assert.Single(Factory.Hub<MainHub>().ToGroup(graph.Evaluation.Id), x => x.Method == MainHubMethods.EvaluationDeleted);
        Assert.Equal(graph.Evaluation.Id, broadcast.Argument);
    }

    [Fact]
    public async Task Delete_is_forbidden_for_a_caller_holding_only_EditEvaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.EditEvaluation]).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        await using var context = NewContext();
        Assert.True(await context.Evaluations.AnyAsync(x => x.Id == graph.Evaluation.Id, Ct));
    }

    [Fact]
    public async Task Delete_is_forbidden_for_a_caller_holding_ManageEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnNewEvaluation(EvaluationPermission.ManageEvaluation).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));
    }

    [Fact]
    public async Task Delete_removes_the_evaluation_and_its_scoring_model_copy_for_a_caller_holding_ManageEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ManageEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.NoContent, await Client(actor).DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        await using var context = NewContext();
        Assert.False(await context.Evaluations.AnyAsync(x => x.Id == graph.Evaluation.Id, Ct));
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == graph.ScoringModel.Id, Ct));
    }

    [Fact]
    public async Task Delete_is_forbidden_for_a_caller_holding_only_EditEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).DeleteAsync($"api/evaluations/{graph.Evaluation.Id}", Ct));

        await using var context = NewContext();
        Assert.True(await context.Evaluations.AnyAsync(x => x.Id == graph.Evaluation.Id, Ct));
    }

    [Fact]
    public async Task DownloadJson_answers_a_file_named_for_the_evaluation_to_a_caller_holding_ViewEvaluation_on_it()
    {
        var graph = await Seed("Exported");
        var actor = await Actor().OnEvaluation(graph.Evaluation.Id, permissions: [EvaluationPermission.ViewEvaluation]).SeedAsync();

        var response = await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        Assert.Equal("Exported.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains(graph.Team.Id.ToString(), await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task DownloadJson_is_forbidden_for_a_caller_holding_ViewEvaluation_only_on_another_evaluation()
    {
        var graph = await Seed();
        var actor = await Actor().OnNewEvaluation(EvaluationPermission.ViewEvaluation).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct));
    }

    [Fact]
    public async Task DownloadJson_answers_a_file_named_for_the_evaluation_to_a_caller_holding_ViewEvaluations()
    {
        var graph = await Seed("Exported");
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        var response = await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        Assert.Equal("Exported.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains(graph.Team.Id.ToString(), await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task DownloadJson_is_forbidden_for_a_caller_holding_only_ObserveEvaluations()
    {
        var graph = await Seed();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct));
    }

    [Fact]
    public async Task UploadJson_imports_a_downloaded_evaluation_as_a_new_one_for_a_caller_holding_CreateEvaluations_and_ViewScoringModels()
    {
        var graph = await Seed("Round Trip");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateEvaluations, SystemPermission.ViewScoringModels).SeedAsync();

        var imported = await ReadAsync<Evaluation>(await Client(actor).PostAsync("api/evaluations/json", Upload(exported), Ct));

        Assert.NotEqual(graph.Evaluation.Id, imported.Id);
        Assert.Equal("Round Trip - Importer", imported.Description);
        await using var context = NewContext();
        Assert.Equal(1, await context.Teams.CountAsync(x => x.EvaluationId == imported.Id, Ct));
    }

    /// <summary>The file names a scoring model that exists, which the caller cannot view: no row is created.</summary>
    [Fact]
    public async Task UploadJson_is_forbidden_on_an_existing_scoring_model_for_a_caller_holding_only_CreateEvaluations()
    {
        var graph = await Seed("Round Trip");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PostAsync("api/evaluations/json", Upload(exported), Ct));

        await using var context = NewContext();
        Assert.Equal((1, 1), (await context.Evaluations.CountAsync(Ct), await context.ScoringModels.CountAsync(Ct)));
    }

    /// <summary>
    /// When the file's scoring model isn't in the database, upload creates it from the file, so its
    /// severity levels are checked the way a save is.
    /// </summary>
    [Fact]
    public async Task UploadJson_refuses_a_new_scoring_model_with_invalid_severity_levels()
    {
        var graph = await Seed("Bad Levels");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        var newModelId = Guid.NewGuid().ToString();
        json["ScoringModelId"] = newModelId;
        var scoringModel = json["ScoringModel"]!.AsObject();
        scoringModel["Id"] = newModelId;
        scoringModel["SeverityLevels"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["Name"] = "Low", ["MinimumScore"] = 0, ["Color"] = "red" });

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync("api/evaluations/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.Contains("'red' is not a #rrggbb color (severity level 1)", error.Title);
        await using var context = NewContext();
        Assert.Equal([graph.Evaluation.Id], await context.Evaluations.Select(x => x.Id).ToListAsync(Ct));
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == Guid.Parse(newModelId), Ct));
    }

    /// <summary>A scoring model created from the file is its own content only: the file's submissions are left out.</summary>
    [Fact]
    public async Task UploadJson_creates_a_new_scoring_model_without_the_files_submissions()
    {
        var graph = await Seed("New Model");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        var newModelId = Guid.NewGuid();
        json["ScoringModelId"] = newModelId.ToString();
        var scoringModel = json["ScoringModel"]!.AsObject();
        scoringModel["Id"] = newModelId.ToString();
        scoringModel["Submissions"] = System.Text.Json.Nodes.JsonNode.Parse($$$"""
            {"$id":"900","$values":[{"$id":"901","MoveNumber":5,"EvaluationId":"{{{graph.Evaluation.Id}}}",
              "User":{"$id":"902","Id":"{{{Guid.NewGuid()}}}","Name":"From the file"}}]}
            """);
        var before = await Counts();

        var imported = await ReadAsync<Evaluation>(await RootClient.PostAsync("api/evaluations/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.NotEqual(graph.ScoringModel.Id, imported.ScoringModelId);
        // the file's own scoring model, and the evaluation's copy of it
        Assert.Equal((before.Users, before.Submissions, before.ScoringModels + 2), await Counts());

        Task<(int Users, int Submissions, int ScoringModels)> Counts() => ReadBack(async db => (
            await db.Users.CountAsync(Ct), await db.Submissions.CountAsync(x => x.MoveNumber == 5, Ct), await db.ScoringModels.CountAsync(Ct)));
    }

    /// <summary>A file's new scoring model is refused the embedded URL a save would be.</summary>
    [Fact]
    public async Task UploadJson_refuses_a_new_scoring_model_with_a_javascript_embedded_url_and_stores_nothing()
    {
        var graph = await Seed("Bad Url");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        var newModelId = Guid.NewGuid();
        json["ScoringModelId"] = newModelId.ToString();
        var scoringModel = json["ScoringModel"]!.AsObject();
        scoringModel["Id"] = newModelId.ToString();
        scoringModel["RightSideEmbeddedUrl"] = "javascript:alert(document.domain)";
        NewTeamType(json);
        var before = await RowCounts();

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync("api/evaluations/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.Equal($"The evaluation \"Bad Url\" in the file can't be imported with its scoring model \"{graph.ScoringModel.Description}\" ({newModelId}): {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.FixTheFile}", error.Title);
        Assert.Equal(before, await RowCounts());
    }

    /// <summary>
    /// The file names a stored scoring model saved before the URL was checked, and a team type that doesn't exist:
    /// the refusal comes before the team type would be created, so nothing is written.
    /// </summary>
    [Fact]
    public async Task UploadJson_refuses_a_stored_scoring_model_with_a_javascript_embedded_url_before_creating_team_types()
    {
        var graph = await Seed("Bad Url");
        await using (var arrange = NewContext())
        {
            await arrange.ScoringModels.Where(x => x.Id == graph.ScoringModel.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RightSideEmbeddedUrl, "javascript:alert(document.domain)"), Ct);
        }
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        var newTeamTypeId = NewTeamType(json);
        var before = await RowCounts();

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync("api/evaluations/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.Equal($"The evaluation \"Bad Url\" in the file can't be imported with the scoring model \"{graph.ScoringModel.Description}\" ({graph.ScoringModel.Id}): {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.EditTheScoringModel}", error.Title);
        Assert.Equal(before, await RowCounts());
        await using var context = NewContext();
        Assert.False(await context.TeamTypes.AnyAsync(x => x.Id == newTeamTypeId, Ct));
    }

    // points the file's first team at a team type that doesn't exist yet, which upload would create
    private static Guid NewTeamType(System.Text.Json.Nodes.JsonObject evaluation)
    {
        var id = Guid.NewGuid();
        var team = ValuesOf(evaluation["Teams"])[0]!.AsObject();
        team["TeamTypeId"] = id.ToString();
        team["TeamType"]!["Id"] = id.ToString();
        team["TeamType"]!["Name"] = "Imported Type";
        return id;
    }

    // the rows a refused create, copy or upload must leave as they were
    private async Task<(int Evaluations, int ScoringModels, int Categories, int Options, int Teams, int TeamTypes, int Moves, int Memberships)> RowCounts()
    {
        await using var context = NewContext();
        return (await context.Evaluations.CountAsync(Ct), await context.ScoringModels.CountAsync(Ct), await context.ScoringCategories.CountAsync(Ct),
            await context.ScoringOptions.CountAsync(Ct), await context.Teams.CountAsync(Ct), await context.TeamTypes.CountAsync(Ct),
            await context.Moves.CountAsync(Ct), await context.EvaluationMemberships.CountAsync(Ct));
    }

    // a list in an exported file, a plain array or the $values of a preserved reference
    private static System.Text.Json.Nodes.JsonArray ValuesOf(System.Text.Json.Nodes.JsonNode list)
        => list is System.Text.Json.Nodes.JsonArray array ? array : list!["$values"]!.AsArray();

    [Fact]
    public async Task UploadJson_is_forbidden_for_a_caller_holding_only_EditEvaluations()
    {
        var graph = await Seed("Round Trip");
        var exported = await (await RootClient.GetAsync($"api/evaluations/{graph.Evaluation.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync("api/evaluations/json", Upload(exported), Ct));

        await using var context = NewContext();
        Assert.Equal(1, await context.Evaluations.CountAsync(Ct));
    }

    private Task<EvaluationGraph> Seed(string description = "Test Evaluation") =>
        TestScenario.SeedEvaluationAsync(Db, Ct, description);

    private static object NewEvaluation(Guid id, Guid scoringModelId) => new
    {
        id,
        description = "New Evaluation",
        status = "Active",
        scoringModelId,
        situationTime = TestData.DefaultDateCreated
    };

    private static EvaluationBody Body(EvaluationEntity evaluation, string description) =>
        new(evaluation.Id, description, evaluation.Status.ToString(), evaluation.ScoringModelId, evaluation.SituationTime);

    private static MultipartFormDataContent Upload(byte[] file)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        return new MultipartFormDataContent { { content, "ToUpload", "evaluation.json" } };
    }

    private sealed record EvaluationBody(Guid Id, string Description, string Status, Guid ScoringModelId, DateTime SituationTime);
}
