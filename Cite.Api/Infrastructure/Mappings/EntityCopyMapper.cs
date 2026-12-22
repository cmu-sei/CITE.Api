// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System.Collections.Generic;
using System.Linq;
using Cite.Api.Data.Models;
using Riok.Mapperly.Abstractions;

namespace Cite.Api.Infrastructure.Mappings;

/// <summary>
/// Copies of entities, for the scoring model and evaluation copies and uploads. Each copy is a new object
/// with every member of the original but the id, which is left empty; the caller gives it a new id,
/// parents and owner. The navigations each copy leaves out are listed on it.
/// </summary>
[Mapper(UseDeepCloning = true)]
public static partial class EntityCopyMapper
{
    /// <summary>A copy of the scoring model, with its own severity levels.</summary>
    /// <remarks>
    /// The categories are copied by the caller, one by one; memberships and submissions are not copied. An
    /// uploaded file can carry submissions, but they belong to an evaluation, not to its scoring model.
    /// </remarks>
    [MapperIgnoreTarget(nameof(ScoringModelEntity.Id))]
    [MapperIgnoreTarget(nameof(ScoringModelEntity.ScoringCategories))]
    [MapperIgnoreTarget(nameof(ScoringModelEntity.Memberships))]
    [MapperIgnoreTarget(nameof(ScoringModelEntity.Submissions))]
    public static partial ScoringModelEntity ToCopy(this ScoringModelEntity source);

    [MapperIgnoreTarget(nameof(ScoringCategoryEntity.Id))]
    [MapperIgnoreTarget(nameof(ScoringCategoryEntity.ScoringModel))]
    [MapperIgnoreTarget(nameof(ScoringCategoryEntity.ScoringOptions))]
    public static partial ScoringCategoryEntity ToCopy(this ScoringCategoryEntity source);

    [MapperIgnoreTarget(nameof(ScoringOptionEntity.Id))]
    [MapperIgnoreTarget(nameof(ScoringOptionEntity.ScoringCategory))]
    public static partial ScoringOptionEntity ToCopy(this ScoringOptionEntity source);

    /// <remarks>The scoring model, teams and moves are copied by the caller; submissions and memberships are not copied.</remarks>
    [MapperIgnoreTarget(nameof(EvaluationEntity.Id))]
    [MapperIgnoreTarget(nameof(EvaluationEntity.ScoringModel))]
    [MapperIgnoreTarget(nameof(EvaluationEntity.Teams))]
    [MapperIgnoreTarget(nameof(EvaluationEntity.Moves))]
    [MapperIgnoreTarget(nameof(EvaluationEntity.Submissions))]
    [MapperIgnoreTarget(nameof(EvaluationEntity.Memberships))]
    public static partial EvaluationEntity ToCopy(this EvaluationEntity source);

    [MapperIgnoreTarget(nameof(TeamEntity.Id))]
    [MapperIgnoreTarget(nameof(TeamEntity.Evaluation))]
    [MapperIgnoreTarget(nameof(TeamEntity.TeamType))]
    [MapperIgnoreTarget(nameof(TeamEntity.TeamUsers))]
    [MapperIgnoreTarget(nameof(TeamEntity.Memberships))]
    [MapperIgnoreTarget(nameof(TeamEntity.Submissions))]
    public static partial TeamEntity ToCopy(this TeamEntity source);

    [MapperIgnoreTarget(nameof(MoveEntity.Id))]
    [MapperIgnoreTarget(nameof(MoveEntity.Evaluation))]
    public static partial MoveEntity ToCopy(this MoveEntity source);

    // A missing list is copied as an empty one.
    private static List<SeverityLevelEntity> CopySeverityLevels(List<SeverityLevelEntity> source) =>
        source == null ? [] : source.Select(x => CopySeverityLevel(x)).ToList();

    private static partial SeverityLevelEntity CopySeverityLevel(SeverityLevelEntity source);
}
