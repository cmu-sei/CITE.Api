// Copyright 2022 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license, please see LICENSE.md in the project root for license information or contact permission@sei.cmu.edu for full terms.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Cite.Api.Data;
using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Authorization;
using Cite.Api.Infrastructure.Exceptions;
using Cite.Api.Infrastructure.Extensions;
using Cite.Api.Infrastructure.QueryParameters;
using Cite.Api.ViewModels;
using Microsoft.CodeAnalysis.Elfie.Model.Map;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.SignalR;
using Cite.Api.Hubs;
using Cite.Api.Infrastructure.Mappings;

namespace Cite.Api.Services
{
    public interface IScoringModelService
    {
        Task<IEnumerable<ViewModels.ScoringModel>> GetAsync(ScoringModelGet queryParameters, bool canViewAll, CancellationToken ct);
        Task<ViewModels.ScoringModel> GetAsync(Guid id, bool hasPermission, bool viewAsAdmin, CancellationToken ct);
        Task<ViewModels.ScoringModel> CreateAsync(ViewModels.CreateScoringModelRequest scoringModel, CancellationToken ct);
        Task<ViewModels.ScoringModel> CopyAsync(Guid scoringModelId, CancellationToken ct, string descriptionSuffix = null);
        Task<ScoringModelEntity> InternalScoringModelEntityCopyAsync(ScoringModelEntity scoringModelEntity, CancellationToken ct, string descriptionSuffix = null);
        Task<Tuple<MemoryStream, string>> DownloadJsonAsync(Guid scoringModelId, CancellationToken ct);
        Task<ScoringModel> UploadJsonAsync(FileForm form, CancellationToken ct);
        Task<ViewModels.ScoringModel> UpdateAsync(Guid id, ViewModels.UpdateScoringModelRequest scoringModel, CancellationToken ct);
        Task AttachToEvaluationAsync(Guid scoringModelId, Guid evaluationId, CancellationToken ct);
        Task<bool> DeleteAsync(Guid id, CancellationToken ct);
    }

    public class ScoringModelService : IScoringModelService
    {
        private readonly CiteContext _context;
        private readonly ICiteAuthorizationService _authorizationService;
        private readonly ClaimsPrincipal _user;
        private readonly ILogger<IScoringModelService> _logger;
        private readonly IHubContext<MainHub> _mainHub;

        public ScoringModelService(
            CiteContext context,
            ICiteAuthorizationService authorizationService,
            IPrincipal user,
            ILogger<IScoringModelService> logger,
            IHubContext<MainHub> mainHub)
        {
            _context = context;
            _authorizationService = authorizationService;
            _user = user as ClaimsPrincipal;
            _logger = logger;
            _mainHub = mainHub;
        }

        public async Task<IEnumerable<ViewModels.ScoringModel>> GetAsync(ScoringModelGet queryParameters, bool canViewAll, CancellationToken ct)
        {
            // filter based on user
            var userId = Guid.Empty;
            var hasUserId = !String.IsNullOrEmpty(queryParameters.UserId);
            if (hasUserId)
            {
                Guid.TryParse(queryParameters.UserId, out userId);
            }
            // filter based on archive status.  NOTE:  Archived scoring models are NOT included by default
            var includeArchived = queryParameters.IncludeArchived != null && (bool)queryParameters.IncludeArchived;
            // filter based on description
            string description = queryParameters.Description;
            var hasDescription = !String.IsNullOrEmpty(description);
            IQueryable<ScoringModelEntity> scoringModels = _context.ScoringModels;
            // the ones the user created, the ones a membership, their own or a group's, lets them view, and for a
            // caller who can edit every evaluation, every evaluation's own
            if (!canViewAll)
            {
                var currentUserId = _user.GetId();
                var viewableIds = _authorizationService.GetScoringModelPermissions()
                    .Where(x => x.Permissions.Contains(ScoringModelPermission.ViewScoringModel))
                    .Select(x => x.ScoringModelId)
                    .ToList();
                var canEditEvaluations = _authorizationService.GetSystemPermissions().Contains(SystemPermission.EditEvaluations);
                scoringModels = scoringModels.Where(sm =>
                    sm.CreatedBy == currentUserId ||
                    viewableIds.Contains(sm.Id) ||
                    (canEditEvaluations && sm.EvaluationId != null));
            }
            var scoringModelList = await scoringModels.Where(sm =>
                (!hasUserId || sm.CreatedBy == userId) &&
                (includeArchived || sm.Status != ItemStatus.Archived) &&
                (!hasDescription || sm.Description.Contains(description))
            ).ToListAsync(ct);

            return scoringModelList.Select(x => x.ToScoringModel()).ToList();
        }

        public async Task<ViewModels.ScoringModel> GetAsync(Guid id, bool hasPermission, bool viewAsAdmin, CancellationToken ct)
        {
            var item = await _context.ScoringModels
                .Include(sm => sm.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .AsNoTracking()
                .SingleOrDefaultAsync(sm => sm.Id == id, ct);
            if (item == null)
                throw new EntityNotFoundException<ScoringModelEntity>("ScoringModel not found with ID=" + id.ToString());
            if (item.EvaluationId == null && !viewAsAdmin)
                throw new ForbiddenException();
            // make sure the user has permission
            if (!hasPermission && !viewAsAdmin)
            {
                var userId = _user.GetId();
                hasPermission = await _context.TeamMemberships.AnyAsync(m => m.Team.EvaluationId == item.EvaluationId && m.UserId == userId, ct);
                if (!hasPermission)
                    throw new ForbiddenException();
            }
            var scoringModel = item.ToScoringModel();
            // only show scoring model calculations to those who can view as Admins;
            // redacted after mapping so IsScored still reflects the real equation
            if (!viewAsAdmin)
            {
                foreach (var scoringCategory in scoringModel.ScoringCategories)
                {
                    scoringCategory.CalculationEquation = "Redacted";
                    scoringCategory.ScoringWeight = 0.0;
                }
            }

            return scoringModel;
        }

        public async Task<ViewModels.ScoringModel> CreateAsync(ViewModels.CreateScoringModelRequest scoringModel, CancellationToken ct)
        {
            // a new scoring model is a template: no evaluation
            var userId = _user.GetId();
            var scoringModelEntity = scoringModel.ToEntity();
            scoringModelEntity.Id = scoringModel.Id != Guid.Empty ? scoringModel.Id : Guid.NewGuid();
            scoringModelEntity.CreatedBy = userId;
            // its categories and options are new rows of it: the server gives them their IDs and parents
            foreach (var category in scoringModel.ScoringCategories ?? [])
            {
                var categoryEntity = new ScoringCategoryEntity
                {
                    Id = Guid.NewGuid(),
                    ScoringModelId = scoringModelEntity.Id,
                    CreatedBy = userId,
                    DisplayOrder = category.DisplayOrder,
                    Description = category.Description,
                    CalculationEquation = category.CalculationEquation,
                    IsModifierRequired = category.IsModifierRequired,
                    ScoringWeight = category.ScoringWeight,
                    MoveNumberFirstDisplay = category.MoveNumberFirstDisplay,
                    MoveNumberLastDisplay = category.MoveNumberLastDisplay,
                    ScoringOptionSelection = category.ScoringOptionSelection,
                };
                foreach (var option in category.ScoringOptions ?? [])
                {
                    categoryEntity.ScoringOptions.Add(new ScoringOptionEntity
                    {
                        Id = Guid.NewGuid(),
                        ScoringCategoryId = categoryEntity.Id,
                        CreatedBy = userId,
                        DisplayOrder = option.DisplayOrder,
                        Description = option.Description,
                        IsModifier = option.IsModifier,
                        Value = option.Value,
                    });
                }
                scoringModelEntity.ScoringCategories.Add(categoryEntity);
            }

            _context.ScoringModels.Add(scoringModelEntity);
            AddOwner(scoringModelEntity.Id, userId);
            await _context.SaveChangesAsync(ct);

            return await GetAsync(scoringModelEntity.Id, true, true, ct);
        }

        public async Task<ViewModels.ScoringModel> CopyAsync(Guid scoringModelId, CancellationToken ct, string descriptionSuffix = null)
        {
            var scoringModelEntity = await _context.ScoringModels
                .AsNoTracking()
                .Include(m => m.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .AsSplitQuery()
                .SingleOrDefaultAsync(m => m.Id == scoringModelId);
            if (scoringModelEntity == null)
                throw new EntityNotFoundException<ScoringModelEntity>("ScoringModel not found with ID=" + scoringModelId.ToString());

            var newScoringModelEntity = await InternalScoringModelEntityCopyAsync(scoringModelEntity, ct, descriptionSuffix);
            var scoringModel = newScoringModelEntity.ToScoringModel();

            return scoringModel;
        }

        public async Task<ScoringModelEntity> InternalScoringModelEntityCopyAsync(ScoringModelEntity scoringModelEntity, CancellationToken ct, string descriptionSuffix = null)
        {
            // the copy is written straight to the database, so the API models' URL check hasn't run on its source,
            // a stored model or a file: it is refused here, before anything is written; uploads check first, with
            // their own reason
            EmbeddedUrlRules.ThrowIfInvalid(scoringModelEntity.RightSideEmbeddedUrl,
                $"The {EmbeddedUrlRules.Name(scoringModelEntity)} can't be copied", EmbeddedUrlRules.EditTheScoringModel);
            var currentUserId = _user.GetId();
            var username = (await _context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == _user.GetId(), ct))?.Name ?? "Unknown";
            descriptionSuffix ??= " *copy by " + username + "*";
            var newScoringModelId = Guid.NewGuid();
            var originalCategories = scoringModelEntity.ScoringCategories?.ToList() ?? new List<ScoringCategoryEntity>();

            _logger.LogInformation($"Starting scoring model copy: {scoringModelEntity.Description} ({scoringModelEntity.Id}) -> {newScoringModelId}. Categories: {originalCategories.Count}, Options: {originalCategories.Sum(c => c.ScoringOptions?.Count ?? 0)}");

            // Build the entire scoring model graph in memory before saving
            var newScoringModel = scoringModelEntity.ToCopy();
            newScoringModel.Id = newScoringModelId;
            newScoringModel.CreatedBy = currentUserId;
            newScoringModel.Description = scoringModelEntity.Description + descriptionSuffix;
            // a copy is a template; a caller that needs it on an evaluation attaches it afterwards
            newScoringModel.EvaluationId = null;
            newScoringModel.ScoringCategories = new List<ScoringCategoryEntity>();

            foreach (var originalCategory in originalCategories)
            {
                var newCategory = originalCategory.ToCopy();
                newCategory.Id = Guid.NewGuid();
                newCategory.ScoringModelId = newScoringModelId;
                newCategory.CreatedBy = currentUserId;
                newCategory.ScoringOptions = new List<ScoringOptionEntity>();

                if (originalCategory.ScoringOptions != null)
                {
                    foreach (var originalOption in originalCategory.ScoringOptions)
                    {
                        var newOption = originalOption.ToCopy();
                        newOption.Id = Guid.NewGuid();
                        newOption.ScoringCategoryId = newCategory.Id;
                        newOption.CreatedBy = currentUserId;
                        newCategory.ScoringOptions.Add(newOption);
                    }
                }

                newScoringModel.ScoringCategories.Add(newCategory);
            }

            // Single save for the entire graph
            _context.ScoringModels.Add(newScoringModel);
            AddOwner(newScoringModelId, currentUserId);
            await _context.SaveChangesAsync(ct);

            _logger.LogInformation($"Successfully copied scoring model {newScoringModelId}");

            // Retrieve the complete scoring model with all relationships
            scoringModelEntity = await _context.ScoringModels
                .Include(m => m.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .AsNoTracking()
                .AsSplitQuery()
                .SingleOrDefaultAsync(sm => sm.Id == newScoringModelId, ct);

            return scoringModelEntity;
        }

        /// <summary>
        /// Makes the creator the scoring model's Owner, as an evaluation's creator is. The caller saves.
        /// </summary>
        private void AddOwner(Guid scoringModelId, Guid userId) =>
            _context.ScoringModelMemberships.Add(new ScoringModelMembershipEntity(scoringModelId, userId, null)
            {
                RoleId = ScoringModelRoleEntityDefaults.ScoringModelOwnerRoleId
            });

        public async Task<Tuple<MemoryStream, string>> DownloadJsonAsync(Guid scoringModelId, CancellationToken ct)
        {
            var scoringModel = await _context.ScoringModels
                .Include(m => m.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .AsSplitQuery()
                .SingleOrDefaultAsync(sm => sm.Id == scoringModelId, ct);
            if (scoringModel == null)
            {
                throw new EntityNotFoundException<ScoringModelEntity>("ScoringModel not found " + scoringModelId);
            }

            var scoringModelJson = "";
            var options = new JsonSerializerOptions()
            {
                ReferenceHandler = ReferenceHandler.Preserve
            };
            scoringModelJson = JsonSerializer.Serialize(scoringModel, options);
            // convert string to stream
            byte[] byteArray = Encoding.ASCII.GetBytes(scoringModelJson);
            MemoryStream memoryStream = new MemoryStream(byteArray);
            var filename = scoringModel.Description.ToLower().EndsWith(".json") ? scoringModel.Description : scoringModel.Description + ".json";

            return System.Tuple.Create(memoryStream, filename);
        }

        public async Task<ScoringModel> UploadJsonAsync(FileForm form, CancellationToken ct)
        {
            var uploadItem = form.ToUpload;
            var scoringModelJson = "";
            using (StreamReader reader = new StreamReader(uploadItem.OpenReadStream()))
            {
                // convert stream to string
                scoringModelJson = reader.ReadToEnd();
            }
            var options = new JsonSerializerOptions()
            {
                ReferenceHandler = ReferenceHandler.Preserve
            };
            var scoringModelEntity = JsonSerializer.Deserialize<ScoringModelEntity>(scoringModelJson, options);
            // a template this user can see that already has the file's id is reused as is, not overwritten or copied
            var existingScoringModel = await _context.ScoringModels
                .AsNoTracking()
                .Include(m => m.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .AsSplitQuery()
                .SingleOrDefaultAsync(m => m.Id == scoringModelEntity.Id && m.EvaluationId == null, ct);
            if (existingScoringModel != null &&
                await _authorizationService.AuthorizeAsync<ScoringModel>(existingScoringModel.Id, [SystemPermission.ViewScoringModels], [ScoringModelPermission.ViewScoringModel], ct))
            {
                return existingScoringModel.ToScoringModel();
            }
            // the file is read straight into the database model, so the API model's checks haven't run
            SeverityLevelRules.ThrowIfInvalid(scoringModelEntity.SeverityLevels);
            EmbeddedUrlRules.ThrowIfInvalid(scoringModelEntity.RightSideEmbeddedUrl,
                $"The {EmbeddedUrlRules.Name(scoringModelEntity)} in the file can't be imported", EmbeddedUrlRules.FixTheFile);
            // make a copy and add it to the database, keeping the file's description unless it is already in use
            var descriptionInUse = await _context.ScoringModels.AnyAsync(m => m.Description == scoringModelEntity.Description, ct);
            scoringModelEntity = await InternalScoringModelEntityCopyAsync(scoringModelEntity, ct, descriptionInUse ? null : "");

            return scoringModelEntity.ToScoringModel();
        }

        public async Task<ViewModels.ScoringModel> UpdateAsync(Guid id, ViewModels.UpdateScoringModelRequest scoringModel, CancellationToken ct)
        {
            var scoringModelToUpdate = await _context.ScoringModels.SingleOrDefaultAsync(v => v.Id == id, ct);
            if (scoringModelToUpdate == null)
                throw new EntityNotFoundException<ScoringModel>();

            scoringModel.ApplyTo(scoringModelToUpdate);
            scoringModelToUpdate.ModifiedBy = _user.GetId();
            await _context.SaveChangesAsync(ct);

            return await GetAsync(scoringModelToUpdate.Id, true, true, ct);
        }

        /// <summary>
        /// Makes a scoring model copy the live model of an evaluation. Only evaluation creation calls this;
        /// no endpoint sets a scoring model's evaluation.
        /// </summary>
        public async Task AttachToEvaluationAsync(Guid scoringModelId, Guid evaluationId, CancellationToken ct)
        {
            var scoringModel = await _context.ScoringModels.SingleOrDefaultAsync(m => m.Id == scoringModelId, ct)
                ?? throw new EntityNotFoundException<ScoringModel>();
            scoringModel.EvaluationId = evaluationId;
            scoringModel.ModifiedBy = _user.GetId();
            await _context.SaveChangesAsync(ct);
        }

        public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
        {
            var scoringModelToDelete = await _context.ScoringModels.SingleOrDefaultAsync(v => v.Id == id, ct);
            if (scoringModelToDelete == null)
                throw new EntityNotFoundException<ScoringModel>();

            _context.ScoringModels.Remove(scoringModelToDelete);
            await _context.SaveChangesAsync(ct);

            return true;
        }

    }
}
