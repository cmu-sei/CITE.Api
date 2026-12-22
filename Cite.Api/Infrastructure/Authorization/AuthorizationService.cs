// Copyright 2024 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cite.Api.Data;
using Cite.Api.Data.Enumerations;
using Cite.Api.ViewModels;
using Cite.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Cite.Api.Infrastructure.Authorization;

public interface ICiteAuthorizationService
{
    Task<bool> AuthorizeAsync(
        SystemPermission[] requiredSystemPermissions,
        CancellationToken cancellationToken);

    Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        EvaluationPermission[] requiredEvaluationPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType;

    /// <summary>
    /// A scoring-model-scoped check. EditEvaluations also gives ViewScoringModel and EditScoringModel on every
    /// scoring model that belongs to an evaluation, as EditEvaluation on one evaluation gives them on its own.
    /// </summary>
    Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        ScoringModelPermission[] requiredScoringModelPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType;

    Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        TeamPermission[] requiredTeamPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType;

    /// <summary>Whether any of the caller's teams in the evaluation holds one of the team permissions, as the evaluation's official score is read.</summary>
    Task<bool> AuthorizeAnyTeamAsync(
        Guid evaluationId,
        TeamPermission[] requiredTeamPermissions,
        CancellationToken cancellationToken);

    IEnumerable<Guid> GetAuthorizedEvaluationIds();
    IEnumerable<SystemPermission> GetSystemPermissions();
    IEnumerable<EvaluationPermissionClaim> GetEvaluationPermissions(Guid? evaluationId = null);
    IEnumerable<ScoringModelPermissionClaim> GetScoringModelPermissions(Guid? scoringModelId = null);
    IEnumerable<TeamPermissionClaim> GetTeamPermissions(Guid? evaluationId = null);
}

public class AuthorizationService(
    IAuthorizationService authService,
    IIdentityResolver identityResolver,
    CiteContext dbContext) : ICiteAuthorizationService
{
    public async Task<bool> AuthorizeAsync(
        SystemPermission[] requiredSystemPermissions,
        CancellationToken cancellationToken)
    {
        return await HasSystemPermission<IAuthorizationType>(requiredSystemPermissions);
    }

    public async Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        EvaluationPermission[] requiredEvaluationPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType
    {
        var claimsPrincipal = identityResolver.GetClaimsPrincipal();
        bool succeeded = await HasSystemPermission<IAuthorizationType>(requiredSystemPermissions);

        if (!succeeded && resourceId.HasValue)
        {
            var evaluationId = await GetEvaluationId<T>(resourceId.Value, cancellationToken);

            if (evaluationId != null)
            {
                var evaluationPermissionRequirement = new EvaluationPermissionRequirement(requiredEvaluationPermissions, evaluationId.Value);
                var evaluationPermissionResult = await authService.AuthorizeAsync(claimsPrincipal, null, evaluationPermissionRequirement);

                succeeded = evaluationPermissionResult.Succeeded;
            }

        }

        return succeeded;
    }

    public async Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        ScoringModelPermission[] requiredScoringModelPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType
    {
        var claimsPrincipal = identityResolver.GetClaimsPrincipal();
        bool succeeded = await HasSystemPermission<IAuthorizationType>(requiredSystemPermissions);

        if (!succeeded && resourceId.HasValue)
        {
            var scoringModelId = await GetScoringModelId<T>(resourceId.Value, cancellationToken);

            if (scoringModelId != null)
            {
                var scoringModelPermissionRequirement = new ScoringModelPermissionRequirement(requiredScoringModelPermissions, scoringModelId.Value);
                var scoringModelPermissionResult = await authService.AuthorizeAsync(claimsPrincipal, null, scoringModelPermissionRequirement);

                succeeded = scoringModelPermissionResult.Succeeded;

                if (!succeeded &&
                    requiredScoringModelPermissions.Any(x => x is ScoringModelPermission.ViewScoringModel or ScoringModelPermission.EditScoringModel) &&
                    await HasSystemPermission<IAuthorizationType>([SystemPermission.EditEvaluations]))
                {
                    succeeded = await dbContext.ScoringModels.AnyAsync(x => x.Id == scoringModelId && x.EvaluationId != null, cancellationToken);
                }
            }

        }

        return succeeded;
    }

    public async Task<bool> AuthorizeAsync<T>(
        Guid? resourceId,
        SystemPermission[] requiredSystemPermissions,
        TeamPermission[] requiredTeamPermissions,
        CancellationToken cancellationToken) where T : IAuthorizationType
    {
        var claimsPrincipal = identityResolver.GetClaimsPrincipal();
        bool succeeded = await HasSystemPermission<IAuthorizationType>(requiredSystemPermissions);

        if (!succeeded && resourceId.HasValue)
        {
            var evaluationId = await GetTeamId<T>(resourceId.Value, cancellationToken);

            if (evaluationId != null)
            {
                var evaluationPermissionRequirement = new TeamPermissionRequirement(requiredTeamPermissions, evaluationId.Value);
                var evaluationPermissionResult = await authService.AuthorizeAsync(claimsPrincipal, null, evaluationPermissionRequirement);

                succeeded = evaluationPermissionResult.Succeeded;
            }

        }

        return succeeded;
    }

    public async Task<bool> AuthorizeAnyTeamAsync(
        Guid evaluationId,
        TeamPermission[] requiredTeamPermissions,
        CancellationToken cancellationToken)
    {
        // the caller's team claims name its teams; only those in the evaluation count
        var teamIds = GetTeamPermissions()
            .Where(x => x.Permissions.Any(requiredTeamPermissions.Contains))
            .Select(x => x.TeamId)
            .ToList();
        if (teamIds.Count == 0)
            return false;

        return await dbContext.Teams.AnyAsync(x => x.EvaluationId == evaluationId && teamIds.Contains(x.Id), cancellationToken);
    }

    public IEnumerable<Guid> GetAuthorizedEvaluationIds()
    {
        return identityResolver.GetClaimsPrincipal().Claims
            .Where(x => x.Type == AuthorizationConstants.EvaluationPermissionClaimType)
            .Select(x => EvaluationPermissionClaim.FromString(x.Value).EvaluationId)
            .ToList();
    }

    public IEnumerable<SystemPermission> GetSystemPermissions()
    {
        var principal = identityResolver.GetClaimsPrincipal();
        var claims = principal.Claims;
        var permissions = claims
           .Where(x => x.Type == AuthorizationConstants.PermissionClaimType)
           .Select(x =>
           {
               if (Enum.TryParse<SystemPermission>(x.Value, out var permission))
                   return permission;

               return (SystemPermission?)null;
           })
           .Where(x => x.HasValue)
           .Select(x => x.Value)
           .ToList();
        return permissions;
    }

    public IEnumerable<EvaluationPermissionClaim> GetEvaluationPermissions(Guid? evaluationId = null)
    {
        var permissions = identityResolver.GetClaimsPrincipal().Claims
           .Where(x => x.Type == AuthorizationConstants.EvaluationPermissionClaimType)
           .Select(x => EvaluationPermissionClaim.FromString(x.Value));

        if (evaluationId.HasValue)
        {
            permissions = permissions.Where(x => x.EvaluationId == evaluationId.Value);
        }

        return permissions;
    }

    public IEnumerable<ScoringModelPermissionClaim> GetScoringModelPermissions(Guid? scoringModelId = null)
    {
        var permissions = identityResolver.GetClaimsPrincipal().Claims
           .Where(x => x.Type == AuthorizationConstants.ScoringModelPermissionClaimType)
           .Select(x => ScoringModelPermissionClaim.FromString(x.Value));

        if (scoringModelId.HasValue)
        {
            permissions = permissions.Where(x => x.ScoringModelId == scoringModelId.Value);
        }

        return permissions;
    }

    public IEnumerable<TeamPermissionClaim> GetTeamPermissions(Guid? teamId = null)
    {
        var permissions = identityResolver.GetClaimsPrincipal().Claims
           .Where(x => x.Type == AuthorizationConstants.TeamPermissionClaimType)
           .Select(x => TeamPermissionClaim.FromString(x.Value));

        if (teamId.HasValue)
        {
            permissions = permissions.Where(x => x.TeamId == teamId.Value);
        }

        return permissions;
    }

    private async Task<bool> HasSystemPermission<T>(
        SystemPermission[] requiredSystemPermissions) where T : IAuthorizationType
    {
        var claimsPrincipal = identityResolver.GetClaimsPrincipal();
        var permissionRequirement = new SystemPermissionRequirement(requiredSystemPermissions);
        var permissionResult = await authService.AuthorizeAsync(claimsPrincipal, null, permissionRequirement);

        return permissionResult.Succeeded;
    }

    // Each resolver reads the scope from the stored record and returns null when the record does not exist,
    // so a caller with no system permission is refused instead of answered with a 500.
    private async Task<Guid?> GetEvaluationId<T>(Guid resourceId, CancellationToken cancellationToken)
    {
        return typeof(T) switch
        {
            var t when t == typeof(Evaluation) => resourceId,
            var t when t == typeof(EvaluationMembership) => await GetEvaluationIdFromEvaluationMembership(resourceId, cancellationToken),
            var t when t == typeof(Team) => await GetEvaluationIdFromTeam(resourceId, cancellationToken),
            var t when t == typeof(TeamMembership) => await GetEvaluationIdFromTeamMembership(resourceId, cancellationToken),
            var t when t == typeof(Move) => await GetEvaluationIdFromMove(resourceId, cancellationToken),
            var t when t == typeof(ViewModels.Action) => await GetEvaluationIdFromAction(resourceId, cancellationToken),
            var t when t == typeof(Duty) => await GetEvaluationIdFromDuty(resourceId, cancellationToken),
            var t when t == typeof(Submission) => await GetEvaluationIdFromSubmission(resourceId, cancellationToken),
            var t when t == typeof(SubmissionCategory) => await GetEvaluationIdFromSubmissionCategory(resourceId, cancellationToken),
            var t when t == typeof(SubmissionOption) => await GetEvaluationIdFromSubmissionOption(resourceId, cancellationToken),
            var t when t == typeof(SubmissionComment) => await GetEvaluationIdFromSubmissionComment(resourceId, cancellationToken),
            // a scoring model belongs to an evaluation only when it is the evaluation's own copy; a template resolves to null
            var t when t == typeof(ScoringModel) => await GetEvaluationIdFromScoringModel(resourceId, cancellationToken),
            var t when t == typeof(ScoringCategory) => await GetEvaluationIdFromScoringCategory(resourceId, cancellationToken),
            var t when t == typeof(ScoringOption) => await GetEvaluationIdFromScoringOption(resourceId, cancellationToken),
            _ => throw new NotImplementedException($"Handler for type {typeof(T).Name} is not implemented.")
        };
    }

    private async Task<Guid?> GetScoringModelId<T>(Guid resourceId, CancellationToken cancellationToken)
    {
        return typeof(T) switch
        {
            var t when t == typeof(ScoringModel) => resourceId,
            var t when t == typeof(Evaluation) => await GetScoringModelIdFromEvaluation(resourceId, cancellationToken),
            var t when t == typeof(ScoringCategory) => await GetScoringModelIdFromScoringCategory(resourceId, cancellationToken),
            var t when t == typeof(ScoringOption) => await GetScoringModelIdFromScoringOption(resourceId, cancellationToken),
            var t when t == typeof(ScoringModelMembership) => await GetScoringModelIdFromScoringModelMembership(resourceId, cancellationToken),
            _ => throw new NotImplementedException($"Handler for type {typeof(T).Name} is not implemented.")
        };
    }

    private async Task<Guid?> GetTeamId<T>(Guid resourceId, CancellationToken cancellationToken)
    {
        return typeof(T) switch
        {
            var t when t == typeof(Team) => resourceId,
            var t when t == typeof(TeamMembership) => await GetTeamIdFromTeamMembership(resourceId, cancellationToken),
            var t when t == typeof(ViewModels.Action) => await GetTeamIdFromAction(resourceId, cancellationToken),
            var t when t == typeof(Duty) => await GetTeamIdFromDuty(resourceId, cancellationToken),
            _ => throw new NotImplementedException($"Handler for type {typeof(T).Name} is not implemented.")
        };
    }

    private Task<Guid?> GetEvaluationIdFromEvaluationMembership(Guid id, CancellationToken cancellationToken) =>
        dbContext.EvaluationMemberships
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromTeam(Guid id, CancellationToken cancellationToken) =>
        dbContext.Teams
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromTeamMembership(Guid id, CancellationToken cancellationToken) =>
        dbContext.TeamMemberships
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.Team.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromMove(Guid id, CancellationToken cancellationToken) =>
        dbContext.Moves
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromAction(Guid id, CancellationToken cancellationToken) =>
        dbContext.Actions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromDuty(Guid id, CancellationToken cancellationToken) =>
        dbContext.Duties
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromSubmission(Guid id, CancellationToken cancellationToken) =>
        dbContext.Submissions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromSubmissionCategory(Guid id, CancellationToken cancellationToken) =>
        dbContext.SubmissionCategories
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.Submission.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromSubmissionOption(Guid id, CancellationToken cancellationToken) =>
        dbContext.SubmissionOptions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.SubmissionCategory.Submission.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromSubmissionComment(Guid id, CancellationToken cancellationToken) =>
        dbContext.SubmissionComments
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.SubmissionOption.SubmissionCategory.Submission.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromScoringModel(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringModels
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromScoringCategory(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringCategories
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringModel.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetEvaluationIdFromScoringOption(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringOptions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringCategory.ScoringModel.EvaluationId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetScoringModelIdFromEvaluation(Guid id, CancellationToken cancellationToken) =>
        dbContext.Evaluations
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringModelId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetScoringModelIdFromScoringCategory(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringCategories
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringModelId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetScoringModelIdFromScoringOption(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringOptions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringCategory.ScoringModelId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetScoringModelIdFromScoringModelMembership(Guid id, CancellationToken cancellationToken) =>
        dbContext.ScoringModelMemberships
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.ScoringModelId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetTeamIdFromTeamMembership(Guid id, CancellationToken cancellationToken) =>
        dbContext.TeamMemberships
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.TeamId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetTeamIdFromAction(Guid id, CancellationToken cancellationToken) =>
        dbContext.Actions
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.TeamId)
            .FirstOrDefaultAsync(cancellationToken);

    private Task<Guid?> GetTeamIdFromDuty(Guid id, CancellationToken cancellationToken) =>
        dbContext.Duties
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.TeamId)
            .FirstOrDefaultAsync(cancellationToken);

}
