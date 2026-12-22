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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Cite.Api.Data;
using Cite.Api.Data.Enumerations;
using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Authorization;
using Cite.Api.Infrastructure.Exceptions;
using Cite.Api.Infrastructure.Extensions;
using Cite.Api.Infrastructure.QueryParameters;
using Cite.Api.ViewModels;
using Cite.Api.Infrastructure.Mappings;

namespace Cite.Api.Services
{
    public interface IEvaluationService
    {
        Task<IEnumerable<ViewModels.Evaluation>> GetAsync(EvaluationGet queryParameters, CancellationToken ct);
        Task<IEnumerable<ViewModels.Evaluation>> GetMineAsync(CancellationToken ct);
        Task<ViewModels.Evaluation> GetAsync(Guid id, CancellationToken ct);
        Task<ViewModels.Evaluation> CreateAsync(ViewModels.Evaluation evaluation, CancellationToken ct);
        Task<ViewModels.Evaluation> CopyAsync(Guid evaluationId, CancellationToken ct);
        Task<Tuple<MemoryStream, string>> DownloadJsonAsync(Guid evaluationId, CancellationToken ct);
        Task<Evaluation> UploadJsonAsync(FileForm form, CancellationToken ct);
        Task<ViewModels.Evaluation> UpdateAsync(Guid id, ViewModels.UpdateEvaluationRequest evaluation, CancellationToken ct);
        Task<ViewModels.Evaluation> UpdateSituationAsync(Guid id, EvaluationSituation evaluationSituation, CancellationToken ct);
        Task<ViewModels.Evaluation> SetCurrentMoveAsync(Guid id, int moveNumber, CancellationToken ct);
        Task<bool> DeleteAsync(Guid id, CancellationToken ct);
    }

    public class EvaluationService : IEvaluationService
    {
        private readonly CiteContext _context;
        private readonly ClaimsPrincipal _user;
        private readonly ISubmissionService _submissionService;
        private readonly ILogger<EvaluationService> _logger;
        private readonly IMoveService _moveService;
        private readonly IScoringModelService _scoringModelService;
        private readonly ITeamTypeService _teamTypeService;
        private readonly IUserClaimsService _userClaimsService;
        private readonly ICiteAuthorizationService _authorizationService;

        public EvaluationService(
            CiteContext context,
            IPrincipal user,
            ISubmissionService submissionService,
            IMoveService moveService,
            IScoringModelService scoringModelService,
            ITeamTypeService teamTypeService,
            IUserClaimsService userClaimsService,
            ICiteAuthorizationService authorizationService,
            ILogger<EvaluationService> logger)
        {
            _context = context;
            _user = user as ClaimsPrincipal;
            _submissionService = submissionService;
            _moveService = moveService;
            _scoringModelService = scoringModelService;
            _teamTypeService = teamTypeService;
            _userClaimsService = userClaimsService;
            _authorizationService = authorizationService;
            _logger = logger;
        }

        public async Task<IEnumerable<Evaluation>> GetAsync(EvaluationGet queryParameters, CancellationToken ct)
        {
            IQueryable<EvaluationEntity> evaluations = null;
            // filter based on user
            if (!String.IsNullOrEmpty(queryParameters.UserId))
            {
                Guid userId;
                Guid.TryParse(queryParameters.UserId, out userId);
                evaluations = _context.Evaluations
                    .Include(e => e.Moves)
                    .Where(sm => sm.CreatedBy == userId);
            }
            // filter based on Scoring Model
            if (!String.IsNullOrEmpty(queryParameters.ScoringModelId))
            {
                Guid scoringModelId;
                Guid.TryParse(queryParameters.ScoringModelId, out scoringModelId);
                if (evaluations == null)
                {
                    evaluations = _context.Evaluations
                        .Include(e => e.Moves)
                        .Where(sm => sm.CreatedBy == scoringModelId);
                }
                else
                {
                    evaluations = evaluations.Where(sm => sm.CreatedBy == scoringModelId);
                }
            }
            // filter based on description
            if (!String.IsNullOrEmpty(queryParameters.Description))
            {
                if (evaluations == null)
                {
                    evaluations = _context.Evaluations
                        .Include(e => e.Moves)
                        .Where(sm => sm.Description.Contains(queryParameters.Description));
                }
                else
                {
                    evaluations = evaluations.Where(sm => sm.Description.Contains(queryParameters.Description));
                }
            }
            else if (evaluations == null)
            {
                evaluations = _context.Evaluations.Include(e => e.Moves);
            }

            return (await evaluations.ToListAsync()).Select(x => x.ToEvaluation()).ToList();
        }

        public async Task<IEnumerable<ViewModels.Evaluation>> GetMineAsync(CancellationToken ct)
        {
            var userId = _user.GetId();

            return await GetUserEvaluationsAsync(userId, ct);
        }

        private async Task<IEnumerable<ViewModels.Evaluation>> GetUserEvaluationsAsync(Guid userId, CancellationToken ct)
        {
            var currentUserId = _user.GetId();
            var evaluationIdList = await _context.TeamMemberships
                .Where(tu => tu.UserId == userId)
                .Select(tu => tu.Team.EvaluationId)
                .ToListAsync(ct);
            var evaluationList = await _context.Evaluations
                .Where(e => evaluationIdList.Contains(e.Id) && e.Status != ItemStatus.Cancelled && e.Status != ItemStatus.Archived)
                .ToListAsync(ct);

            return evaluationList.Select(x => x.ToEvaluation()).ToList();
        }

        public async Task<ViewModels.Evaluation> GetAsync(Guid id, CancellationToken ct)
        {
            var item = await _context.Evaluations
                .Include(e => e.Teams)
                .Include(e => e.Moves)
                .SingleOrDefaultAsync(sm => sm.Id == id, ct);

            return item.ToEvaluation();
        }

        public async Task<ViewModels.Evaluation> CreateAsync(ViewModels.Evaluation evaluation, CancellationToken ct)
        {
            evaluation.Id = evaluation.Id != Guid.Empty ? evaluation.Id : Guid.NewGuid();
            evaluation.CreatedBy = _user.GetId();
            var template = await _context.ScoringModels.AsNoTracking()
                .Where(m => m.Id == evaluation.ScoringModelId)
                .Select(m => new ScoringModelEntity { Id = m.Id, Description = m.Description, RightSideEmbeddedUrl = m.RightSideEmbeddedUrl })
                .SingleOrDefaultAsync(ct);
            if (template == null)
                throw new EntityNotFoundException<ScoringModel>("ScoringModel not found with ID=" + evaluation.ScoringModelId.ToString());
            await AuthorizeScoringModelCopyAsync(evaluation.ScoringModelId, ct);
            // the evaluation gets a copy of the template, which is not copied with a URL saved before it was checked
            EmbeddedUrlRules.ThrowIfInvalid(template.RightSideEmbeddedUrl,
                $"The evaluation \"{evaluation.Description}\" can't be created from the {EmbeddedUrlRules.Name(template)}", EmbeddedUrlRules.EditTheScoringModel);

            await using var transaction = await _context.Database.BeginTransactionAsync(ct);
            // create a scoring model copy
            var newScoringModel = await _scoringModelService.CopyAsync(evaluation.ScoringModelId, ct, " => on " + evaluation.Description);
            evaluation.ScoringModelId = newScoringModel.Id;
            var evaluationEntity = evaluation.ToEntity();
            evaluationEntity.SituationTime = evaluationEntity.SituationTime.ToUniversalTime();
            _context.Evaluations.Add(evaluationEntity);
            await _context.SaveChangesAsync(ct);
            evaluation = await GetAsync(evaluationEntity.Id, ct);
            // make the copy the evaluation's live scoring model
            await _scoringModelService.AttachToEvaluationAsync(newScoringModel.Id, evaluation.Id, ct);
            // create a default move, if necessary
            if (evaluation.Moves.Count() == 0)
            {
                ViewModels.Move move = new Move();
                move.Description = "Default Move";
                move.MoveNumber = 0;
                move.SituationTime = evaluation.SituationTime;
                move.EvaluationId = evaluation.Id;
                await _moveService.CreateAsync(move, ct);
            }
            var createOwnerMembership = new EvaluationMembershipEntity()
            {
                UserId = _user.GetId(),
                EvaluationId = evaluationEntity.Id,
                RoleId = EvaluationRoleDefaults.EvaluationOwnerRoleId
            };
            await _context.EvaluationMemberships.AddAsync(createOwnerMembership, ct);
            await _context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            await _userClaimsService.RefreshClaims(_user.GetId());

            return await GetAsync(evaluation.Id, ct);
        }

        public async Task<ViewModels.Evaluation> CopyAsync(Guid evaluationId, CancellationToken ct)
        {
            var evaluationEntity = await _context.Evaluations
                .AsNoTracking()
                .Include(e => e.Teams)
                .Include(e => e.Moves)
                .Include(e => e.ScoringModel)
                    .ThenInclude(sm => sm.ScoringCategories)
                        .ThenInclude(sc => sc.ScoringOptions)
                .AsSplitQuery()
                .SingleOrDefaultAsync(e => e.Id == evaluationId, ct);
            if (evaluationEntity == null)
                throw new EntityNotFoundException<EvaluationEntity>("Evaluation not found with ID=" + evaluationId.ToString());

            var newEvaluationEntity = await privateEvaluationCopyAsync(evaluationEntity, ct);
            var evaluation = newEvaluationEntity.ToEvaluation();

            return evaluation;
        }

        private async Task<EvaluationEntity> privateEvaluationCopyAsync(EvaluationEntity oldEval, CancellationToken ct)
        {
            if (oldEval.ScoringModel == null)
            {
                throw new InvalidOperationException("Cannot copy evaluation: ScoringModel is null");
            }
            // the scoring model copy is written straight to the database, like the scoring model service's copies,
            // so it is refused here, before anything is written; an upload checks first, with its own reason
            EmbeddedUrlRules.ThrowIfInvalid(oldEval.ScoringModel.RightSideEmbeddedUrl,
                $"The evaluation \"{oldEval.Description}\" ({oldEval.Id}) can't be copied with its {EmbeddedUrlRules.Name(oldEval.ScoringModel)}", EmbeddedUrlRules.EditTheScoringModel);

            var currentUserId = _user.GetId();
            var username = (await _context.Users.AsNoTracking()
                .SingleOrDefaultAsync(u => u.Id == currentUserId, ct))?.Name ?? "Unknown";

            var newEvalId = Guid.NewGuid();
            var newScoringModelId = Guid.NewGuid();

            // --- Build ScoringModel subgraph ---
            var oldSm = oldEval.ScoringModel;
            var newSm = oldSm.ToCopy();
            newSm.Id = newScoringModelId;
            newSm.CreatedBy = currentUserId;
            newSm.Description = oldSm.Description + " - " + username;
            newSm.EvaluationId = null; // set after evaluation insert
            newSm.ScoringCategories = (oldSm.ScoringCategories ?? Enumerable.Empty<ScoringCategoryEntity>()).Select(oldCat =>
            {
                var newCat = oldCat.ToCopy();
                newCat.Id = Guid.NewGuid();
                newCat.ScoringModelId = newScoringModelId;
                newCat.CreatedBy = currentUserId;
                newCat.ScoringOptions = (oldCat.ScoringOptions ?? Enumerable.Empty<ScoringOptionEntity>()).Select(oldOpt =>
                {
                    var newOpt = oldOpt.ToCopy();
                    newOpt.Id = Guid.NewGuid();
                    newOpt.ScoringCategoryId = newCat.Id;
                    newOpt.CreatedBy = currentUserId;
                    return newOpt;
                }).ToList();
                return newCat;
            }).ToList();

            // --- Build Evaluation subgraph ---
            var newEval = oldEval.ToCopy();
            newEval.Id = newEvalId;
            newEval.CreatedBy = currentUserId;
            newEval.ScoringModelId = newScoringModelId;
            newEval.Description = oldEval.Description + " - " + username;
            newEval.Teams = (oldEval.Teams ?? Enumerable.Empty<TeamEntity>()).Select(oldTeam =>
            {
                var newTeam = oldTeam.ToCopy();
                newTeam.Id = Guid.NewGuid();
                newTeam.EvaluationId = newEvalId;
                newTeam.CreatedBy = currentUserId;
                return newTeam;
            }).ToList();
            newEval.Moves = (oldEval.Moves ?? Enumerable.Empty<MoveEntity>()).Select(oldMove =>
            {
                var newMove = oldMove.ToCopy();
                newMove.Id = Guid.NewGuid();
                newMove.EvaluationId = newEvalId;
                newMove.CreatedBy = currentUserId;
                return newMove;
            }).ToList();

            // --- Save everything in one batch ---
            await using var transaction = await _context.Database.BeginTransactionAsync(ct);
            _context.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                _context.ScoringModels.Add(newSm);       // cascades to categories + options
                _context.Evaluations.Add(newEval);        // cascades to teams + moves
                _context.ScoringModelMemberships.Add(new ScoringModelMembershipEntity(newScoringModelId, currentUserId, null)
                {
                    RoleId = ScoringModelRoleEntityDefaults.ScoringModelOwnerRoleId
                });
                _context.EvaluationMemberships.Add(new EvaluationMembershipEntity
                {
                    UserId = currentUserId,
                    EvaluationId = newEvalId,
                    RoleId = EvaluationRoleDefaults.EvaluationOwnerRoleId
                });
                await _context.SaveChangesAsync(ct);      // Save 1: all inserts

                // Link scoring model back to evaluation
                newSm.EvaluationId = newEvalId;
                _context.Entry(newSm).Property(e => e.EvaluationId).IsModified = true;
                await _context.SaveChangesAsync(ct);      // Save 2: single UPDATE
                await transaction.CommitAsync(ct);
            }
            finally
            {
                _context.ChangeTracker.AutoDetectChangesEnabled = true;
            }

            await _userClaimsService.RefreshClaims(currentUserId);

            // Return the full entity
            return await _context.Evaluations
                .Include(m => m.Teams).ThenInclude(t => t.TeamType)
                .Include(m => m.Moves)
                .AsSplitQuery()
                .SingleOrDefaultAsync(e => e.Id == newEvalId, ct);
        }

        public async Task<Tuple<MemoryStream, string>> DownloadJsonAsync(Guid evaluationId, CancellationToken ct)
        {
            var evaluation = await _context.Evaluations
                .Include(m => m.ScoringModel)
                .ThenInclude(m => m.ScoringCategories)
                .ThenInclude(sc => sc.ScoringOptions)
                .Include(m => m.Teams)
                .ThenInclude(t => t.TeamType)
                .Include(m => m.Moves)
                .AsSplitQuery()
                .SingleOrDefaultAsync(sm => sm.Id == evaluationId, ct);
            if (evaluation == null)
            {
                throw new EntityNotFoundException<EvaluationEntity>("Evaluation not found " + evaluationId);
            }

            var evaluationJson = "";
            var options = new JsonSerializerOptions()
            {
                ReferenceHandler = ReferenceHandler.Preserve
            };
            evaluationJson = JsonSerializer.Serialize(evaluation, options);
            // convert string to stream
            byte[] byteArray = Encoding.ASCII.GetBytes(evaluationJson);
            MemoryStream memoryStream = new MemoryStream(byteArray);
            var filename = evaluation.Description.ToLower().EndsWith(".json") ? evaluation.Description : evaluation.Description + ".json";

            return System.Tuple.Create(memoryStream, filename);
        }

        public async Task<Evaluation> UploadJsonAsync(FileForm form, CancellationToken ct)
        {
            var uploadItem = form.ToUpload;
            var evaluationJson = "";
            using (StreamReader reader = new StreamReader(uploadItem.OpenReadStream()))
            {
                // convert stream to string
                evaluationJson = reader.ReadToEnd();
            }
            var options = new JsonSerializerOptions()
            {
                ReferenceHandler = ReferenceHandler.Preserve
            };
            var evaluationEntity = JsonSerializer.Deserialize<EvaluationEntity>(evaluationJson, options);

            if (evaluationEntity == null)
            {
                throw new InvalidOperationException("Failed to deserialize evaluation JSON");
            }

            // if the scoring model doesn't exist, create it; one that exists is copied only for a caller who can view it
            var exists = await _context.ScoringModels.AnyAsync(m => m.Id == evaluationEntity.ScoringModelId, ct);
            if (exists)
            {
                await AuthorizeScoringModelCopyAsync(evaluationEntity.ScoringModelId, ct);
            }
            else
            {
                if (evaluationEntity.ScoringModel == null)
                {
                    throw new InvalidOperationException("Uploaded evaluation does not contain a ScoringModel object and the ScoringModelId does not exist in the database");
                }

                // the file is read straight into the database model, so the API model's checks haven't run
                SeverityLevelRules.ThrowIfInvalid(evaluationEntity.ScoringModel.SeverityLevels);
                EmbeddedUrlRules.ThrowIfInvalid(evaluationEntity.ScoringModel.RightSideEmbeddedUrl,
                    $"The evaluation \"{evaluationEntity.Description}\" in the file can't be imported with its {EmbeddedUrlRules.Name(evaluationEntity.ScoringModel)}", EmbeddedUrlRules.FixTheFile);
                var newScoringModel = await _scoringModelService.InternalScoringModelEntityCopyAsync(evaluationEntity.ScoringModel, ct);
                evaluationEntity.ScoringModelId = newScoringModel.Id;
            }

            // Load the scoring model from the database to ensure all relationships are properly loaded
            var scoringModelFromDb = await _context.ScoringModels
                .AsNoTracking()
                .Include(sm => sm.ScoringCategories)
                    .ThenInclude(sc => sc.ScoringOptions)
                .SingleOrDefaultAsync(sm => sm.Id == evaluationEntity.ScoringModelId, ct);

            if (scoringModelFromDb != null)
            {
                // Use the scoring model from the database if it was found
                evaluationEntity.ScoringModel = scoringModelFromDb;
            }
            else if (evaluationEntity.ScoringModel == null)
            {
                // If we couldn't find it in the DB and it's not in the JSON, that's an error
                throw new InvalidOperationException($"ScoringModel with ID {evaluationEntity.ScoringModelId} could not be found or created.");
            }
            // else: use the scoring model from the uploaded JSON

            // the evaluation gets a copy of the stored model, which is refused here, before the team types are written,
            // when it holds a URL saved before the URL was checked
            EmbeddedUrlRules.ThrowIfInvalid(evaluationEntity.ScoringModel.RightSideEmbeddedUrl,
                $"The evaluation \"{evaluationEntity.Description}\" in the file can't be imported with the {EmbeddedUrlRules.Name(evaluationEntity.ScoringModel)}", EmbeddedUrlRules.EditTheScoringModel);

            // if TeamTypes don't exist, then create them
            foreach (var team in evaluationEntity.Teams)
            {
                exists = await _context.TeamTypes.AnyAsync(m => m.Id == team.TeamTypeId, ct);
                if (!exists)
                {
                    await _teamTypeService.InternalCreateAsync(team.TeamType.ToTeamType(), ct);
                }
                team.TeamType = null;
            }
            // make a copy and add it to the database
            evaluationEntity = await privateEvaluationCopyAsync(evaluationEntity, ct);

            return evaluationEntity.ToEvaluation();
        }

        /// <summary>An evaluation copies its scoring model, so the caller must be able to view an existing one.</summary>
        /// <summary>Refuses to copy an existing scoring model the caller cannot view; the callers check that it exists.</summary>
        private async Task AuthorizeScoringModelCopyAsync(Guid scoringModelId, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<ScoringModel>(scoringModelId, [SystemPermission.ViewScoringModels], [ScoringModelPermission.ViewScoringModel], ct))
                throw new ForbiddenException("The scoring model cannot be viewed by the caller.");
        }

        public async Task<ViewModels.Evaluation> UpdateAsync(Guid id, ViewModels.UpdateEvaluationRequest evaluation, CancellationToken ct)
        {
            var evaluationToUpdate = await _context.Evaluations.SingleOrDefaultAsync(v => v.Id == id, ct);
            if (evaluationToUpdate == null)
                throw new EntityNotFoundException<Evaluation>();

            // make sure no evaluation user is on more than one team if setting this evaluation to Active
            if (evaluation.Status == ItemStatus.Active && evaluationToUpdate.Status != ItemStatus.Active)
            {
                // get the teams for this evaluation
                var evaluationTeamList = await _context.Teams
                    .Include(t => t.Memberships)
                    .ThenInclude(tu => tu.User)
                    .Where(t => t.EvaluationId == id)
                    .AsNoTracking()
                    .ToListAsync();
                if (evaluationTeamList.Any())
                {
                    var evaluationTeamMemberships = new List<TeamMembershipEntity>();
                    foreach (var team in evaluationTeamList)
                    {
                        evaluationTeamMemberships.AddRange(team.Memberships);
                    }
                    var duplicateUserIds = evaluationTeamMemberships
                        .GroupBy(tu => tu.UserId)
                        .Where(g => g.Count() > 1)
                        .Select(g => g.Key);
                    var duplicateTeamMemberships = evaluationTeamMemberships
                        .Where(tu => duplicateUserIds.Contains(tu.UserId))
                        .OrderBy(tu => tu.UserId)
                        .ThenBy(tu => tu.TeamId);
                    if (duplicateTeamMemberships.Any())
                    {
                        var message = "This evaluation cannot be set Active, because a user can only be on one team, which is violated by the following:\n";
                        Guid userId = Guid.Empty;
                        foreach (var teamMembership in duplicateTeamMemberships)
                        {
                            if (teamMembership.UserId != userId)
                            {
                                message = message + "\nUser " + teamMembership.User.Name + " is on team " + evaluationTeamList.Find(t => t.Id == teamMembership.TeamId).Name;
                                userId = teamMembership.UserId;
                            }
                            else
                            {
                                message = message + "\n    and is on team " + evaluationTeamList.Find(t => t.Id == teamMembership.TeamId).Name;
                            }
                        }
                        throw new ArgumentException(message);
                    }
                }
            }
            // okay to update this evaluation
            evaluation.ApplyTo(evaluationToUpdate);
            evaluationToUpdate.SituationTime = evaluation.SituationTime.ToUniversalTime();
            evaluationToUpdate.ModifiedBy = _user.GetId();
            _logger.LogDebug("Saving the Evaluation change");
            await _context.SaveChangesAsync(ct);

            return await GetAsync(evaluationToUpdate.Id, ct);
        }

        public async Task<ViewModels.Evaluation> UpdateSituationAsync(Guid id, EvaluationSituation evaluationSituation, CancellationToken ct)
        {
            var evaluationToUpdate = await _context.Evaluations.SingleOrDefaultAsync(v => v.Id == id, ct);
            if (evaluationToUpdate == null)
                throw new EntityNotFoundException<Evaluation>();

            evaluationToUpdate.SituationTime = evaluationSituation.SituationTime;
            evaluationToUpdate.SituationDescription = evaluationSituation.SituationDescription;
            _context.Evaluations.Update(evaluationToUpdate);
            await _context.SaveChangesAsync(ct);

            var evaluation = await GetAsync(evaluationToUpdate.Id, ct);

            return evaluation;
        }

        public async Task<ViewModels.Evaluation> SetCurrentMoveAsync(Guid id, int moveNumber, CancellationToken ct)
        {
            var evaluationToUpdate = await _context.Evaluations
                .Include(e => e.Moves)
                .SingleOrDefaultAsync(v => v.Id == id, ct);
            if (evaluationToUpdate == null)
                throw new EntityNotFoundException<Evaluation>();
            var move = evaluationToUpdate.Moves.SingleOrDefault(m => m.MoveNumber == moveNumber);
            if (move == null)
                throw new EntityNotFoundException<Move>();

            evaluationToUpdate.ModifiedBy = _user.GetId();
            evaluationToUpdate.CurrentMoveNumber = moveNumber;
            evaluationToUpdate.SituationDescription = move.SituationDescription;
            evaluationToUpdate.SituationTime = move.SituationTime;

            await _context.SaveChangesAsync(ct);

            var updatedEvaluation = await GetAsync(evaluationToUpdate.Id, ct);

            return updatedEvaluation;
        }

        public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
        {
            var evaluationToDelete = await _context.Evaluations.SingleOrDefaultAsync(v => v.Id == id, ct);
            if (evaluationToDelete == null)
                throw new EntityNotFoundException<Evaluation>();

            _context.Evaluations.Remove(evaluationToDelete);
            await _context.SaveChangesAsync(ct);

            return true;
        }
    }

    public class EvaluationSituation
    {
        public DateTime SituationTime { get; set; }
        public string SituationDescription { get; set; }
    }
}
