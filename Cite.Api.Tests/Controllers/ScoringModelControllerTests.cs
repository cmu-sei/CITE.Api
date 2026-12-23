// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Hubs;
using Cite.Api.Tests.Support;
using Cite.Api.ViewModels;

namespace Cite.Api.Tests.Controllers;

/// <summary>
/// <c>ScoringModelController</c>: each gate is a system permission or the matching scoring model permission
/// on the scoring model in the route; a scoring model copied for an evaluation is also readable, redacted, by
/// the members of that evaluation's teams.
/// </summary>
public class ScoringModelControllerTests(DatabaseFixture fixture, CiteAppFactory factory) : ApiTestBase(fixture, factory)
{
    /// <summary>A request with no identity is answered with a 401; the anonymous client is the case under test.</summary>
    [Fact]
    public async Task GetAll_without_an_identity_is_unauthorized()
    {
        await AssertStatus(HttpStatusCode.Unauthorized, await Client().GetAsync("api/scoringModels", Ct));
    }

    [Fact]
    public async Task GetAll_lists_the_unarchived_scoring_models_for_a_caller_holding_ViewScoringModels()
    {
        var active = TestData.ScoringModel("Active Model");
        var archived = TestData.ScoringModel("Archived Model");
        archived.Status = ItemStatus.Archived;
        await Seed(active, archived);
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewScoringModels).SeedAsync();

        var models = await ReadAsync<List<ScoringModel>>(await Client(actor).GetAsync("api/scoringModels", Ct));

        Assert.Contains(models, x => x.Id == active.Id);
        Assert.DoesNotContain(models, x => x.Id == archived.Id);
    }

    [Fact]
    public async Task GetAll_with_includeArchived_lists_the_archived_scoring_models_too()
    {
        var archived = TestData.ScoringModel("Archived Model");
        archived.Status = ItemStatus.Archived;
        await Seed(archived);

        var models = await ReadAsync<List<ScoringModel>>(await RootClient.GetAsync("api/scoringModels?includeArchived=true", Ct));

        Assert.Contains(models, x => x.Id == archived.Id);
    }

    /// <summary>Without ViewScoringModels the list is what the caller created and what a membership lets them view.</summary>
    [Fact]
    public async Task GetAll_lists_the_scoring_models_the_caller_created_or_can_view()
    {
        var actorId = Guid.NewGuid();
        var created = TestData.ScoringModel("Mine");
        created.CreatedBy = actorId;
        var shared = TestData.ScoringModel("Shared");
        var manageOnly = TestData.ScoringModel("Manage only");
        await Seed(created, shared, manageOnly, TestData.ScoringModel("Theirs"));
        var actor = await Actor().WithId(actorId)
            .OnScoringModel(shared.Id, permissions: [ScoringModelPermission.ViewScoringModel])
            .OnScoringModel(manageOnly.Id, permissions: [ScoringModelPermission.ManageScoringModel])
            .SeedAsync();

        var models = await ReadAsync<List<ScoringModel>>(await Client(actor).GetAsync("api/scoringModels", Ct));

        Assert.Equal(new[] { created.Id, shared.Id }.Order(), models.Select(x => x.Id).Order());
    }

    /// <summary>EditEvaluations covers the scoring models of evaluations, not the templates evaluations are created from.</summary>
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task A_caller_holding_EditEvaluations_views_and_edits_only_an_evaluations_scoring_model(bool ofAnEvaluation, HttpStatusCode expected)
    {
        var template = TestData.ScoringModel();
        await Seed(template);
        var owned = (await TestScenario.SeedEvaluationAsync(Db, Ct)).ScoringModel;
        var model = ofAnEvaluation ? owned : template;
        var description = model.Description;
        var client = Client(await Actor().WithSystemPermissions(SystemPermission.EditEvaluations).SeedAsync());

        await AssertStatus(expected, await client.GetAsync($"api/scoringModels/{model.Id}", Ct));
        await AssertStatus(expected, await client.PutAsJsonAsync($"api/scoringModels/{model.Id}", new { id = model.Id, description = "Edited", calculationEquation = "{sum}" }, Ct));
        await AssertStatus(HttpStatusCode.Forbidden, await client.DeleteAsync($"api/scoringModels/{model.Id}", Ct));
        var listed = await ReadAsync<List<ScoringModel>>(await client.GetAsync("api/scoringModels", Ct));

        Assert.Equal(owned.Id, Assert.Single(listed).Id);
        await using var db = NewContext();
        Assert.Equal(ofAnEvaluation ? "Edited" : description, (await db.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).Description);
    }

    [Fact]
    public async Task Get_returns_the_template_with_its_equations_to_a_caller_holding_ViewScoringModel_on_it()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();

        var read = await ReadAsync<ScoringModel>(await Client(actor).GetAsync($"api/scoringModels/{model.Id}", Ct));

        Assert.Equal("{sum}", Assert.Single(read.ScoringCategories).CalculationEquation);
        Assert.Equal([ScoringModelPermission.ViewScoringModel], read.ScoringModelPermissions);
    }

    [Fact]
    public async Task Get_returns_the_template_to_a_caller_holding_ViewScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewScoringModels).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).GetAsync($"api/scoringModels/{model.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_for_a_caller_holding_ViewScoringModel_only_on_another_scoring_model()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{model.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_on_a_template_for_a_caller_holding_only_ObserveEvaluations()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{model.Id}", Ct));
    }

    [Fact]
    public async Task Get_returns_an_evaluations_scoring_model_with_redacted_equations_to_a_member_of_one_of_its_teams()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var actor = await Actor().OnTeam(graph.Team.Id).SeedAsync();

        var read = await ReadAsync<ScoringModel>(await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));

        var category = Assert.Single(read.ScoringCategories);
        Assert.Equal(("Redacted", 0.0, true), (category.CalculationEquation, category.ScoringWeight, category.IsScored));
    }

    /// <summary>The scoresheet and reports show category scores and point values only on scored categories.</summary>
    [Fact]
    public async Task Get_tells_a_member_of_one_of_its_teams_which_categories_are_scored_with_the_equations_redacted()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var unscored = TestData.ScoringCategory(graph.ScoringModel.Id, "Unscored Category", 2);
        unscored.CalculationEquation = null;
        await Seed(unscored);
        var actor = await Actor().OnTeam(graph.Team.Id).SeedAsync();

        var read = await ReadAsync<ScoringModel>(await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));

        Assert.Equal(
            [(graph.Category.Id, "Redacted", true), (unscored.Id, "Redacted", false)],
            read.ScoringCategories.OrderBy(c => c.DisplayOrder).Select(c => (c.Id, c.CalculationEquation, c.IsScored)));
    }

    [Fact]
    public async Task Get_returns_an_evaluations_scoring_model_with_redacted_equations_to_a_caller_holding_ObserveEvaluations()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.ObserveEvaluations).SeedAsync();

        var read = await ReadAsync<ScoringModel>(await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));

        var category = Assert.Single(read.ScoringCategories);
        Assert.Equal(("Redacted", 0.0, true), (category.CalculationEquation, category.ScoringWeight, category.IsScored));
    }

    [Fact]
    public async Task Get_is_forbidden_on_an_evaluations_scoring_model_for_a_member_of_a_team_in_another_evaluation()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        var actor = await Actor().OnNewTeam(other.Evaluation.Id, TeamPermission.ViewTeam).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_on_an_evaluations_scoring_model_for_a_caller_holding_only_ViewEvaluations()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewEvaluations).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));
    }

    [Fact]
    public async Task Get_is_forbidden_on_an_evaluations_scoring_model_for_a_caller_holding_ViewScoringModel_only_on_another_scoring_model()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var actor = await Actor().OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));
    }

    [Fact]
    public async Task Get_answers_an_unknown_scoring_model_with_not_found()
    {
        var id = Guid.NewGuid();

        var error = await AssertApiError(HttpStatusCode.NotFound, await RootClient.GetAsync($"api/scoringModels/{id}", Ct));

        Assert.Equal($"ScoringModel not found with ID={id}", error.Title);
    }

    [Fact]
    public async Task Create_persists_the_scoring_model_for_a_caller_holding_CreateScoringModels()
    {
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var response = await Client(actor).PostAsJsonAsync("api/scoringModels",
            new { description = "Created Model", status = "Active", calculationEquation = "{sum}", useSubmit = true }, Ct);

        var created = await ReadAsync<ScoringModel>(response);
        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == created.Id, Ct);
        Assert.True(stored.UseSubmit);
        Assert.Equal(actor.Id, stored.CreatedBy);
    }

    /// <summary>A create stores every display and scoring flag it is sent, each set the opposite of its default.</summary>
    [Fact]
    public async Task Create_stores_every_flag_sent_with_the_scoring_model()
    {
        var created = await ReadAsync<ScoringModel>(await RootClient.PostAsJsonAsync("api/scoringModels", EveryFlagSet(Guid.Empty, "Flagged Model"), Ct));

        await using var context = NewContext();
        AssertEveryFlagSet(await context.ScoringModels.SingleAsync(x => x.Id == created.Id, Ct));
    }

    [Fact]
    public async Task Create_stores_the_categories_and_options_sent_with_it()
    {
        var id = Guid.NewGuid();

        var created = await ReadAsync<ScoringModel>(await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            id,
            description = "Nested Model",
            status = "Active",
            calculationEquation = "{sum}",
            scoringCategories = new object[]
            {
                new
                {
                    displayOrder = 1, description = "Impact", calculationEquation = "{max}", isModifierRequired = true, scoringWeight = 2.5,
                    moveNumberFirstDisplay = 1, moveNumberLastDisplay = 3, scoringOptionSelection = "Single",
                    scoringOptions = new[]
                    {
                        new { displayOrder = 1, description = "Low", isModifier = false, value = 1.0 },
                        new { displayOrder = 2, description = "Doubled", isModifier = true, value = 2.0 },
                    },
                },
                new { displayOrder = 2, description = "Questions", scoringOptionSelection = "None" },
            },
        }, Ct));

        Assert.Equal(2, created.ScoringCategories.Count);
        await using var context = NewContext();
        var categories = await context.ScoringCategories.Include(x => x.ScoringOptions)
            .Where(x => x.ScoringModelId == id).OrderBy(x => x.DisplayOrder).ToListAsync(Ct);
        Assert.Equal(["Impact", "Questions"], categories.Select(x => x.Description));
        var impact = categories[0];
        Assert.Equal(("{max}", true, 2.5, 1, 3, ScoringOptionSelection.Single, Root.Id),
            (impact.CalculationEquation, impact.IsModifierRequired, impact.ScoringWeight, impact.MoveNumberFirstDisplay,
             impact.MoveNumberLastDisplay, impact.ScoringOptionSelection, impact.CreatedBy));
        Assert.Equal([("Low", false, 1.0), ("Doubled", true, 2.0)],
            impact.ScoringOptions.OrderBy(x => x.DisplayOrder).Select(x => (x.Description, x.IsModifier, x.Value)));
        Assert.Empty(categories[1].ScoringOptions);
    }

    /// <summary>
    /// A new scoring model is a template, and the categories and options sent with it are new rows of it: an
    /// evaluation, and IDs or parents on the categories and options, are not read, so no other model is touched.
    /// </summary>
    [Fact]
    public async Task Create_ignores_an_evaluation_and_the_ids_and_parents_of_its_categories_and_options()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            id,
            description = "Created Model",
            status = "Active",
            evaluationId = graph.Evaluation.Id,
            scoringCategories = new[]
            {
                new
                {
                    id = graph.Category.Id, description = "Hijacked", scoringModelId = graph.ScoringModel.Id, scoringOptionSelection = "Single",
                    scoringOptions = new[] { new { id = graph.Option.Id, description = "Hijacked Option", scoringCategoryId = graph.Category.Id } },
                },
            },
        }, Ct));

        await using var context = NewContext();
        Assert.Null((await context.ScoringModels.SingleAsync(x => x.Id == id, Ct)).EvaluationId);
        var category = await context.ScoringCategories.SingleAsync(x => x.Id == graph.Category.Id, Ct);
        Assert.Equal((graph.ScoringModel.Id, graph.Category.Description), (category.ScoringModelId, category.Description));
        var option = await context.ScoringOptions.SingleAsync(x => x.Id == graph.Option.Id, Ct);
        Assert.Equal((graph.Category.Id, graph.Option.Description), (option.ScoringCategoryId, option.Description));
        var created = await context.ScoringCategories.Include(x => x.ScoringOptions).SingleAsync(x => x.ScoringModelId == id, Ct);
        Assert.NotEqual(graph.Category.Id, created.Id);
        Assert.Equal("Hijacked", created.Description);
        var createdOption = Assert.Single(created.ScoringOptions);
        Assert.NotEqual(graph.Option.Id, createdOption.Id);
    }

    /// <summary>A backwards move range is refused only when the model shows its categories by move number.</summary>
    [Theory]
    [InlineData(999, 1, 3)]
    [InlineData(0, 3, 1)]
    public async Task Create_rejects_a_category_with_an_undefined_selection_or_a_backwards_move_range(int selection, int first, int last)
    {
        var id = Guid.NewGuid();

        var response = await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            id,
            description = "Refused Model",
            status = "Active",
            displayScoringModelByMoveNumber = true,
            scoringCategories = new[] { new { description = "Category", scoringOptionSelection = selection, moveNumberFirstDisplay = first, moveNumberLastDisplay = last } },
        }, Ct);

        await AssertStatus(HttpStatusCode.BadRequest, response);
        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == id, Ct));
    }

    /// <summary>A model that shows every category in every move does not read their moves, so their order is not refused.</summary>
    [Fact]
    public async Task Create_stores_a_backwards_move_range_when_the_model_does_not_show_categories_by_move()
    {
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            id,
            description = "Every Move Model",
            status = "Active",
            displayScoringModelByMoveNumber = false,
            scoringCategories = new[] { new { description = "Category", scoringOptionSelection = "Single", moveNumberFirstDisplay = 3, moveNumberLastDisplay = 1 } },
        }, Ct));

        await using var context = NewContext();
        var category = await context.ScoringCategories.SingleAsync(x => x.ScoringModelId == id, Ct);
        Assert.Equal((3, 1), (category.MoveNumberFirstDisplay, category.MoveNumberLastDisplay));
    }

    [Fact]
    public async Task Create_broadcasts_the_new_scoring_model_to_its_group()
    {
        var id = Guid.NewGuid();

        await AssertStatus(HttpStatusCode.Created, await RootClient.PostAsJsonAsync("api/scoringModels",
            new { id, description = "Broadcast Model", status = "Active" }, Ct));

        var broadcast = Assert.Single(Factory.Hub<MainHub>().ToGroup(id), x => x.Method == MainHubMethods.ScoringModelCreated);
        Assert.Equal("Broadcast Model", Assert.IsType<ScoringModel>(broadcast.Arguments[0]).Description);
    }

    [Fact]
    public async Task Create_is_forbidden_for_a_caller_holding_only_EditScoringModels()
    {
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditScoringModels).SeedAsync();

        var response = await Client(actor).PostAsJsonAsync("api/scoringModels", new { description = "Refused Model", status = "Active" }, Ct);

        await AssertStatus(HttpStatusCode.Forbidden, response);
        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Description == "Refused Model", Ct));
    }

    [Fact]
    public async Task Copy_copies_categories_and_options_for_a_caller_holding_CreateScoringModels_and_ViewScoringModel_on_it()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithName("Copier").WithSystemPermissions(SystemPermission.CreateScoringModels)
            .OnScoringModel(model.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();

        var copy = await ReadAsync<ScoringModel>(await Client(actor).PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        Assert.Equal("Template *copy by Copier*", copy.Description);
        await using var context = NewContext();
        var stored = await context.ScoringModels.Include(x => x.ScoringCategories).ThenInclude(x => x.ScoringOptions).SingleAsync(x => x.Id == copy.Id, Ct);
        Assert.Single(Assert.Single(stored.ScoringCategories).ScoringOptions);
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_CreateScoringModels_and_ViewScoringModel_only_on_another_scoring_model()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));
    }

    [Fact]
    public async Task Copy_copies_categories_and_options_for_a_caller_holding_CreateScoringModels_and_ViewScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithName("Copier").WithSystemPermissions(SystemPermission.CreateScoringModels, SystemPermission.ViewScoringModels).SeedAsync();

        var copy = await ReadAsync<ScoringModel>(await Client(actor).PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        Assert.Equal("Template *copy by Copier*", copy.Description);
        await using var context = NewContext();
        var stored = await context.ScoringModels.Include(x => x.ScoringCategories).ThenInclude(x => x.ScoringOptions).SingleAsync(x => x.Id == copy.Id, Ct);
        Assert.Single(Assert.Single(stored.ScoringCategories).ScoringOptions);
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_CreateScoringModels_and_EditScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels, SystemPermission.EditScoringModels).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id != model.Id && x.Description.StartsWith("Template"), Ct));
    }

    [Fact]
    public async Task Copy_is_forbidden_for_a_caller_holding_only_ViewScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewScoringModels).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id != model.Id && x.Description.StartsWith("Template"), Ct));
    }

    [Fact]
    public async Task Update_changes_the_scoring_model_for_a_caller_holding_EditScoringModel_on_it()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.EditScoringModel]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}", new { id = model.Id, description = "Renamed", status = "Active" }, Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Equal("Renamed", (await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).Description);
    }

    /// <summary>An update stores every display and scoring flag it is sent, each set the opposite of the stored one.</summary>
    [Fact]
    public async Task Update_stores_every_flag_sent_with_the_scoring_model()
    {
        var (model, _) = await SeedTemplate();

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}", EveryFlagSet(model.Id, "Template"), Ct));

        await using var context = NewContext();
        AssertEveryFlagSet(await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct));
    }

    /// <summary>The body attaches the template to another evaluation and rewrites that evaluation's category; neither is applied.</summary>
    [Fact]
    public async Task Update_ignores_an_evaluation_and_categories_in_the_body()
    {
        var (model, _) = await SeedTemplate();
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.EditScoringModel]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}", new
        {
            id = model.Id,
            description = "Renamed",
            status = "Active",
            evaluationId = graph.Evaluation.Id,
            scoringCategories = new[] { new { id = graph.Category.Id, description = "Hijacked", scoringModelId = model.Id } },
        }, Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        await using var context = NewContext();
        Assert.Null((await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).EvaluationId);
        var category = await context.ScoringCategories.SingleAsync(x => x.Id == graph.Category.Id, Ct);
        Assert.Equal((graph.ScoringModel.Id, graph.Category.Description), (category.ScoringModelId, category.Description));
    }

    [Fact]
    public async Task Copy_of_an_evaluations_scoring_model_is_a_template()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);

        var copy = await ReadAsync<ScoringModel>(await RootClient.PostAsync($"api/scoringModels/{graph.ScoringModel.Id}/copy", null, Ct));

        await using var context = NewContext();
        Assert.Null((await context.ScoringModels.SingleAsync(x => x.Id == copy.Id, Ct)).EvaluationId);
        Assert.Equal(graph.ScoringModel.Id, (await context.Evaluations.SingleAsync(x => x.Id == graph.Evaluation.Id, Ct)).ScoringModelId);
    }

    /// <summary>A downloaded evaluation-owned model carries its EvaluationId; the import is a template all the same.</summary>
    [Fact]
    public async Task UploadJson_imports_an_evaluations_scoring_model_as_a_template()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{graph.ScoringModel.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(graph.ScoringModel.Id, imported.Id);
        await using var context = NewContext();
        Assert.Null((await context.ScoringModels.SingleAsync(x => x.Id == imported.Id, Ct)).EvaluationId);
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_only_ViewScoringModel()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();

        var response = await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}", new { id = model.Id, description = "Renamed", status = "Active" }, Ct);

        await AssertStatus(HttpStatusCode.Forbidden, response);
        await using var context = NewContext();
        Assert.Equal("Template", (await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).Description);
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_EditScoringModel_only_on_another_scoring_model()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnNewScoringModel(ScoringModelPermission.EditScoringModel).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}",
            new { id = model.Id, description = "Renamed", status = "Active" }, Ct));
    }

    [Fact]
    public async Task Delete_removes_the_template_and_its_categories_for_a_caller_holding_ManageScoringModel_on_it()
    {
        var (model, category) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.ManageScoringModel]).SeedAsync();

        await AssertStatus(HttpStatusCode.NoContent, await Client(actor).DeleteAsync($"api/scoringModels/{model.Id}", Ct));

        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == model.Id, Ct));
        Assert.False(await context.ScoringCategories.AnyAsync(x => x.Id == category.Id, Ct));
    }

    [Fact]
    public async Task Delete_is_forbidden_for_a_caller_holding_only_EditScoringModel()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.EditScoringModel]).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).DeleteAsync($"api/scoringModels/{model.Id}", Ct));

        await using var context = NewContext();
        Assert.True(await context.ScoringModels.AnyAsync(x => x.Id == model.Id, Ct));
    }

    [Fact]
    public async Task Update_changes_the_scoring_model_for_a_caller_holding_EditScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditScoringModels).SeedAsync();

        await AssertStatus(HttpStatusCode.OK, await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}", new { id = model.Id, description = "Renamed", status = "Active" }, Ct));

        await using var context = NewContext();
        Assert.Equal("Renamed", (await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).Description);
    }

    [Fact]
    public async Task Update_is_forbidden_for_a_caller_holding_only_ViewScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewScoringModels).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).PutAsJsonAsync($"api/scoringModels/{model.Id}", new { id = model.Id, description = "Renamed", status = "Active" }, Ct));

        await using var context = NewContext();
        Assert.Equal("Template", (await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).Description);
    }

    [Fact]
    public async Task Delete_removes_the_template_and_its_categories_for_a_caller_holding_ManageScoringModels()
    {
        var (model, category) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ManageScoringModels).SeedAsync();

        await AssertStatus(HttpStatusCode.NoContent, await Client(actor).DeleteAsync($"api/scoringModels/{model.Id}", Ct));

        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == model.Id, Ct));
        Assert.False(await context.ScoringCategories.AnyAsync(x => x.Id == category.Id, Ct));
    }

    [Fact]
    public async Task Delete_is_forbidden_for_a_caller_holding_only_EditScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditScoringModels).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).DeleteAsync($"api/scoringModels/{model.Id}", Ct));

        await using var context = NewContext();
        Assert.True(await context.ScoringModels.AnyAsync(x => x.Id == model.Id, Ct));
    }

    /// <summary>Deleting the scoring model an evaluation is scored with is answered with a 500, and both stay.</summary>
    [Fact]
    public async Task Delete_answers_a_scoring_model_an_evaluation_uses_with_a_server_error()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);

        var error = await AssertApiError(HttpStatusCode.InternalServerError, await RootClient.DeleteAsync($"api/scoringModels/{graph.ScoringModel.Id}", Ct));
        Assert.StartsWith("An error occurred while saving the entity changes.", error.Detail);

        await using var context = NewContext();
        Assert.True(await context.ScoringModels.AnyAsync(x => x.Id == graph.ScoringModel.Id, Ct));
    }

    [Fact]
    public async Task DownloadJson_answers_the_model_with_its_categories_to_a_caller_holding_ViewScoringModel_on_it()
    {
        var (model, category) = await SeedTemplate();
        var actor = await Actor().OnScoringModel(model.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();

        var response = await Client(actor).GetAsync($"api/scoringModels/{model.Id}/json", Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        Assert.Equal("Template.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains(category.Id.ToString(), await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task DownloadJson_is_forbidden_for_a_caller_holding_ViewScoringModel_only_on_another_scoring_model()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{model.Id}/json", Ct));
    }

    [Fact]
    public async Task DownloadJson_answers_the_model_with_its_categories_to_a_caller_holding_ViewScoringModels()
    {
        var (model, category) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.ViewScoringModels).SeedAsync();

        var response = await Client(actor).GetAsync($"api/scoringModels/{model.Id}/json", Ct);

        await AssertStatus(HttpStatusCode.OK, response);
        Assert.Equal("Template.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains(category.Id.ToString(), await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task DownloadJson_is_forbidden_for_a_caller_holding_only_EditScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditScoringModels).SeedAsync();

        await AssertApiError(HttpStatusCode.Forbidden, await Client(actor).GetAsync($"api/scoringModels/{model.Id}/json", Ct));
    }

    [Fact]
    public async Task UploadJson_imports_a_downloaded_model_as_a_copy_for_a_caller_holding_CreateScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(model.Id, imported.Id);
        Assert.Equal("Template *copy by Importer*", imported.Description);
        Assert.Single(imported.ScoringCategories);
        // the importer owns the copy, so can delete it
        await AssertStatus(HttpStatusCode.NoContent, await Client(actor).DeleteAsync($"api/scoringModels/{imported.Id}", Ct));
    }

    /// <summary>Only the scoring model's own content is saved; submissions, memberships and the users they name are left out.</summary>
    [Fact]
    public async Task UploadJson_saves_nothing_but_the_scoring_models_own_content()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var file = TestData.ScoringModel("From a file");
        var submission = TestData.Submission(file.Id, graph.Evaluation.Id);
        submission.User = TestData.User(name: "From the file");
        file.Submissions.Add(submission);
        file.Memberships.Add(TestData.ScoringModelMembership(file.Id, Root.Id, TestData.ScoringModelRoles.Owner));
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();
        var before = await Counts();
        var json = JsonSerializer.SerializeToUtf8Bytes(file, new JsonSerializerOptions { ReferenceHandler = ReferenceHandler.Preserve });

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(json), Ct));

        Assert.Equal("From a file", imported.Description);
        Assert.False(await ReadBack(db => db.ScoringModelMemberships.AnyAsync(x => x.UserId == Root.Id, Ct)));
        Assert.Equal(before, await Counts());

        Task<(int, int)> Counts() => ReadBack(async db => (await db.Users.CountAsync(Ct), await db.Submissions.CountAsync(Ct)));
    }

    /// <summary>
    /// A file whose id is a template the importer can view answers that template as stored: no copy is made.
    /// </summary>
    [Fact]
    public async Task UploadJson_answers_the_existing_template_unchanged_to_a_caller_holding_CreateScoringModels_and_ViewScoringModels()
    {
        var (model, category) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels, SystemPermission.ViewScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.Equal((model.Id, "Template"), (imported.Id, imported.Description));
        Assert.Equal(category.Id, Assert.Single(imported.ScoringCategories).Id);
        await using var context = NewContext();
        Assert.Equal([model.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task UploadJson_answers_the_existing_template_unchanged_to_a_caller_holding_CreateScoringModels_and_ViewScoringModel_on_it()
    {
        var (model, category) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels)
            .OnScoringModel(model.Id, permissions: [ScoringModelPermission.ViewScoringModel]).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.Equal((model.Id, "Template"), (imported.Id, imported.Description));
        Assert.Equal(category.Id, Assert.Single(imported.ScoringCategories).Id);
        await using var context = NewContext();
        Assert.Equal([model.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task UploadJson_imports_a_copy_for_a_caller_holding_CreateScoringModels_and_ViewScoringModel_only_on_another_scoring_model()
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels)
            .OnNewScoringModel(ScoringModelPermission.ViewScoringModel).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(model.Id, imported.Id);
        Assert.Equal("Template *copy by Importer*", imported.Description);
        await using var context = NewContext();
        Assert.Equal("Template *copy by Importer*", (await context.ScoringModels.SingleAsync(x => x.Id == imported.Id, Ct)).Description);
    }

    /// <summary>The copy keeps the file's description when no stored scoring model has it.</summary>
    [Fact]
    public async Task UploadJson_keeps_the_files_description_when_no_scoring_model_has_it()
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        await using (var arrange = NewContext())
        {
            await arrange.ScoringModels.Where(x => x.Id == model.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Renamed"), Ct);
        }
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(model.Id, imported.Id);
        Assert.Equal("Template", imported.Description);
        await using var context = NewContext();
        Assert.Equal("Template", (await context.ScoringModels.SingleAsync(x => x.Id == imported.Id, Ct)).Description);
    }

    /// <summary>
    /// Only a template is answered as stored: a file whose id is an evaluation's scoring model is imported as a
    /// copy even for a caller who can view every scoring model.
    /// </summary>
    [Fact]
    public async Task UploadJson_imports_a_copy_of_an_evaluations_scoring_model_for_a_caller_holding_CreateScoringModels_and_ViewScoringModels()
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{graph.ScoringModel.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithName("Importer").WithSystemPermissions(SystemPermission.CreateScoringModels, SystemPermission.ViewScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(graph.ScoringModel.Id, imported.Id);
        Assert.Equal($"{graph.ScoringModel.Description} *copy by Importer*", imported.Description);
    }

    [Fact]
    public async Task UploadJson_is_forbidden_for_a_caller_holding_only_EditScoringModels()
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.EditScoringModels).SeedAsync();

        await AssertStatus(HttpStatusCode.Forbidden, await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        await using var context = NewContext();
        Assert.Equal(1, await context.ScoringModels.CountAsync(Ct));
    }

    [Fact]
    public async Task Update_saves_the_severity_levels_sent_with_the_scoring_model()
    {
        var (model, _) = await SeedTemplate();

        var response = await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}", new
        {
            id = model.Id,
            description = "Template",
            status = "Active",
            severityLevels = new[]
            {
                new { name = "Quiet", minimumScore = 0.0, color = "#ffffff", description = "Nothing to report" },
                new { name = "Loud", minimumScore = 50.0, color = "#8B0000", description = "Act now" },
            },
        }, Ct);

        var read = await ReadAsync<ScoringModel>(response);
        Assert.Equal(["Quiet", "Loud"], read.SeverityLevels.Select(x => x.Name));
        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct);
        Assert.Equal(
            [("Quiet", 0.0, "#ffffff", "Nothing to report"), ("Loud", 50.0, "#8B0000", "Act now")],
            stored.SeverityLevels.Select(x => (x.Name, x.MinimumScore, x.Color, x.Description)));
    }

    /// <summary>A caller that predates severity levels, and so leaves them out, doesn't erase the saved ones.</summary>
    [Fact]
    public async Task Update_without_severity_levels_keeps_the_saved_ones()
    {
        var (model, _) = await SeedTemplate(SeverityLevels());

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}",
            new { id = model.Id, description = "Renamed", status = "Active" }, Ct));

        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct);
        Assert.Equal("Renamed", stored.Description);
        Assert.Equal(["Low", "High"], stored.SeverityLevels.Select(x => x.Name));
    }

    [Fact]
    public async Task Update_with_an_empty_list_clears_the_severity_levels()
    {
        var (model, _) = await SeedTemplate(SeverityLevels());

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}",
            new { id = model.Id, description = "Template", status = "Active", severityLevels = Array.Empty<object>() }, Ct));

        await using var context = NewContext();
        Assert.Empty((await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).SeverityLevels);
    }

    [Theory]
    [InlineData("", "#000000", 0.0)]
    [InlineData("Low", "black", 0.0)]
    [InlineData("Low", "#000000", 50.0)]
    public async Task Update_refuses_severity_levels_without_a_name_with_a_bad_color_or_sharing_a_minimum_score(string name, string color, double minimumScore)
    {
        var (model, _) = await SeedTemplate(SeverityLevels());

        var response = await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}", new
        {
            id = model.Id,
            description = "Renamed",
            status = "Active",
            severityLevels = new[]
            {
                new { name, minimumScore, color, description = "" },
                new { name = "High", minimumScore = 50.0, color = "#FF0000", description = "" },
            },
        }, Ct);

        await AssertStatus(HttpStatusCode.BadRequest, response);
        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct);
        Assert.Equal("Template", stored.Description);
        Assert.Equal(["Low", "High"], stored.SeverityLevels.Select(x => x.Name));
    }

    [Fact]
    public async Task Create_saves_the_severity_levels_sent_with_the_scoring_model()
    {
        var created = await ReadAsync<ScoringModel>(await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            description = "Leveled Model",
            status = "Active",
            severityLevels = new[] { new { name = "Only", minimumScore = 0.0, color = "#00FF00", description = "" } },
        }, Ct));

        Assert.Equal("Only", Assert.Single(created.SeverityLevels).Name);
    }

    [Fact]
    public async Task Get_answers_an_empty_list_for_a_scoring_model_saved_before_severity_levels()
    {
        var (model, _) = await SeedTemplate();
        await using (var context = NewContext())
        {
            await context.Database.ExecuteSqlAsync($"UPDATE scoring_models SET severity_levels = NULL WHERE id = {model.Id}", Ct);
        }

        var read = await ReadAsync<ScoringModel>(await RootClient.GetAsync($"api/scoringModels/{model.Id}", Ct));

        Assert.Empty(read.SeverityLevels);
    }

    [Fact]
    public async Task Copy_copies_the_severity_levels()
    {
        var (model, _) = await SeedTemplate(SeverityLevels());

        var copy = await ReadAsync<ScoringModel>(await RootClient.PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == copy.Id, Ct);
        Assert.Equal([("Low", 0.0), ("High", 50.0)], stored.SeverityLevels.Select(x => (x.Name, x.MinimumScore)));
    }

    [Fact]
    public async Task Copy_of_a_scoring_model_saved_before_severity_levels_has_none()
    {
        var (model, _) = await SeedTemplate();
        await using (var context = NewContext())
        {
            await context.Database.ExecuteSqlAsync($"UPDATE scoring_models SET severity_levels = NULL WHERE id = {model.Id}", Ct);
        }

        var copy = await ReadAsync<ScoringModel>(await RootClient.PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        Assert.Empty(copy.SeverityLevels);
    }

    [Fact]
    public async Task UploadJson_imports_the_severity_levels_of_a_downloaded_model()
    {
        var (model, _) = await SeedTemplate(SeverityLevels());
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsByteArrayAsync(Ct);
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json", Upload(exported), Ct));

        Assert.NotEqual(model.Id, imported.Id);
        Assert.Equal(["Low", "High"], imported.SeverityLevels.Select(x => x.Name));
    }

    /// <summary>A file exported before severity levels existed has no severityLevels property.</summary>
    [Fact]
    public async Task UploadJson_imports_a_file_without_severity_levels_with_none()
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        Assert.True(json.Remove(nameof(ScoringModelEntity.SeverityLevels)));
        var actor = await Actor().WithSystemPermissions(SystemPermission.CreateScoringModels).SeedAsync();

        var imported = await ReadAsync<ScoringModel>(await Client(actor).PostAsync("api/scoringModels/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.NotEqual(model.Id, imported.Id);
        Assert.Empty(imported.SeverityLevels);
    }

    /// <summary>A hand-edited file is checked the way a save is, since upload reads it straight into the database model.</summary>
    [Theory]
    [InlineData("Low", "red", 0.0, "'red' is not a #rrggbb color (severity level 1)")]
    [InlineData(" ", "#00FF00", 0.0, "severity level 1 needs a name")]
    [InlineData("Low", "#00FF00", 50.0, "two severity levels share minimum score 50")]
    public async Task UploadJson_refuses_a_file_with_invalid_severity_levels(string name, string color, double minimumScore, string problem)
    {
        var (model, _) = await SeedTemplate(SeverityLevels());
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        json["Id"] = Guid.NewGuid().ToString();
        var first = LevelArray(json)[0]!.AsObject();
        first["Name"] = name;
        first["Color"] = color;
        first["MinimumScore"] = minimumScore;

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync("api/scoringModels/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.Contains(problem, error.Title);
        await using var context = NewContext();
        Assert.Equal([model.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
    }

    // the UI frames the embedded URL, so anything but an absolute http(s) URL is refused
    public static TheoryData<string> RefusedEmbeddedUrls =>
    [
        "javascript:alert(document.domain)",
        "JavaScript:alert(1)",
        " javascript:alert(1)",
        "data:text/html,<script>alert(1)</script>",
        "vbscript:msgbox(1)",
        "file:///etc/passwd",
        "ftp://files.example.com/",
        "about:blank",
        "/api/scoringModels",
        "//evil.example.com/",
        "example.com/dashboard",
        " ",
    ];

    [Theory]
    [MemberData(nameof(RefusedEmbeddedUrls))]
    public async Task Create_refuses_an_embedded_url_that_is_not_absolute_http_or_https(string url)
    {
        var id = Guid.NewGuid();

        var response = await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            id,
            description = "Refused Model",
            status = "Active",
            rightSideDisplay = "EmbeddedUrl",
            rightSideEmbeddedUrl = url,
        }, Ct);

        await AssertStatus(HttpStatusCode.BadRequest, response);
        await using var context = NewContext();
        Assert.False(await context.ScoringModels.AnyAsync(x => x.Id == id, Ct));
    }

    [Theory]
    [InlineData("https://dashboard.example.com/d/1?kiosk=true#panel")]
    [InlineData("http://localhost:3000/")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Create_stores_an_absolute_http_or_https_or_empty_embedded_url(string url)
    {
        var created = await ReadAsync<ScoringModel>(await RootClient.PostAsJsonAsync("api/scoringModels", new
        {
            description = "Embedding Model",
            status = "Active",
            rightSideDisplay = "EmbeddedUrl",
            rightSideEmbeddedUrl = url,
        }, Ct));

        await using var context = NewContext();
        Assert.Equal(url, (await context.ScoringModels.SingleAsync(x => x.Id == created.Id, Ct)).RightSideEmbeddedUrl);
    }

    /// <summary>The URL is checked whatever the right side display, since the author can switch to EmbeddedUrl later.</summary>
    [Theory]
    [MemberData(nameof(RefusedEmbeddedUrls))]
    public async Task Update_refuses_an_embedded_url_that_is_not_absolute_http_or_https(string url)
    {
        var (model, _) = await SeedTemplate(embeddedUrl: "https://example.com/");

        var response = await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}", new
        {
            id = model.Id,
            description = "Renamed",
            status = "Active",
            rightSideDisplay = "ScoreSummary",
            rightSideEmbeddedUrl = url,
        }, Ct);

        await AssertStatus(HttpStatusCode.BadRequest, response);
        await using var context = NewContext();
        var stored = await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct);
        Assert.Equal(("Template", "https://example.com/"), (stored.Description, stored.RightSideEmbeddedUrl));
    }

    [Fact]
    public async Task Update_with_an_empty_embedded_url_clears_it()
    {
        var (model, _) = await SeedTemplate(embeddedUrl: "https://example.com/");

        await AssertStatus(HttpStatusCode.OK, await RootClient.PutAsJsonAsync($"api/scoringModels/{model.Id}",
            new { id = model.Id, description = "Template", status = "Active", rightSideEmbeddedUrl = "" }, Ct));

        await using var context = NewContext();
        Assert.Equal("", (await context.ScoringModels.SingleAsync(x => x.Id == model.Id, Ct)).RightSideEmbeddedUrl);
    }

    /// <summary>A model saved before the URL was checked is not copied; the 400 names it and says what to do.</summary>
    [Fact]
    public async Task Copy_refuses_a_stored_model_with_a_javascript_embedded_url_and_stores_nothing()
    {
        var (model, _) = await SeedTemplate(embeddedUrl: "javascript:alert(document.domain)");

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        Assert.Equal($"The scoring model \"Template\" ({model.Id}) can't be copied: {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.EditTheScoringModel}", error.Title);
        Assert.DoesNotContain("javascript", error.Title);
        await using var context = NewContext();
        Assert.Equal([model.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
        Assert.Equal(1, await context.ScoringCategories.CountAsync(Ct));
    }

    [Fact]
    public async Task Copy_keeps_an_https_embedded_url()
    {
        var (model, _) = await SeedTemplate(embeddedUrl: "https://dashboard.example.com/d/1");

        var copy = await ReadAsync<ScoringModel>(await RootClient.PostAsync($"api/scoringModels/{model.Id}/copy", null, Ct));

        Assert.Equal("https://dashboard.example.com/d/1", copy.RightSideEmbeddedUrl);
    }

    /// <summary>A hand-edited file is checked the way a save is, since upload reads it straight into the database model.</summary>
    [Theory]
    [MemberData(nameof(RefusedEmbeddedUrls))]
    public async Task UploadJson_refuses_a_file_with_an_embedded_url_that_is_not_absolute_http_or_https(string url)
    {
        var (model, _) = await SeedTemplate();
        var exported = await (await RootClient.GetAsync($"api/scoringModels/{model.Id}/json", Ct)).Content.ReadAsStringAsync(Ct);
        var json = System.Text.Json.Nodes.JsonNode.Parse(exported)!.AsObject();
        var fileId = Guid.NewGuid();
        json["Id"] = fileId.ToString();
        json["RightSideEmbeddedUrl"] = url;

        var error = await AssertApiError(HttpStatusCode.BadRequest, await RootClient.PostAsync("api/scoringModels/json",
            Upload(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString())), Ct));

        Assert.Equal($"The scoring model \"Template\" ({fileId}) in the file can't be imported: {EmbeddedUrlRules.Problem}. {EmbeddedUrlRules.FixTheFile}", error.Title);
        await using var context = NewContext();
        Assert.Equal([model.Id], await context.ScoringModels.Select(x => x.Id).ToListAsync(Ct));
        Assert.Equal(1, await context.ScoringCategories.CountAsync(Ct));
    }

    // the levels in an exported file, a plain array or the $values of a preserved reference
    private static System.Text.Json.Nodes.JsonArray LevelArray(System.Text.Json.Nodes.JsonObject scoringModel)
        => scoringModel["SeverityLevels"] is System.Text.Json.Nodes.JsonArray array
            ? array
            : scoringModel["SeverityLevels"]!["$values"]!.AsArray();

    // a body with every flag true, the opposite of a new scoring model's and of SeedTemplate's
    private static object EveryFlagSet(Guid id, string description) => new
    {
        id,
        description,
        status = "Active",
        hideScoresOnScoreSheet = true,
        displayCommentTextBoxes = true,
        displayScoringModelByMoveNumber = true,
        showPastSituationDescriptions = true,
        useSubmit = true,
        useUserScore = true,
        useTeamScore = true,
        useTeamAverageScore = true,
        useTypeAverageScore = true,
        useOfficialScore = true,
    };

    private static void AssertEveryFlagSet(ScoringModelEntity stored) =>
        Assert.Equal((true, true, true, true, true, true, true, true, true, true),
            (stored.HideScoresOnScoreSheet, stored.DisplayCommentTextBoxes, stored.DisplayScoringModelByMoveNumber, stored.ShowPastSituationDescriptions,
             stored.UseSubmit, stored.UseUserScore, stored.UseTeamScore, stored.UseTeamAverageScore, stored.UseTypeAverageScore, stored.UseOfficialScore));

    private static List<SeverityLevelEntity> SeverityLevels() =>
    [
        new() { Name = "Low", MinimumScore = 0, Color = "#00FF00", Description = "Fine" },
        new() { Name = "High", MinimumScore = 50, Color = "#FF0000", Description = "Not fine" },
    ];

    private async Task<(ScoringModelEntity Model, ScoringCategoryEntity Category)> SeedTemplate(List<SeverityLevelEntity> severityLevels = null, string embeddedUrl = null)
    {
        var model = TestData.ScoringModel("Template");
        model.SeverityLevels = severityLevels ?? [];
        model.RightSideEmbeddedUrl = embeddedUrl;
        var category = TestData.ScoringCategory(model.Id);
        await Seed(model, category, TestData.ScoringOption(category.Id));

        return (model, category);
    }

    private static MultipartFormDataContent Upload(byte[] file)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        return new MultipartFormDataContent { { content, "ToUpload", "scoring-model.json" } };
    }
}
