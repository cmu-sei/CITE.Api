// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Cite.Api.Data;

namespace Cite.Api.Services
{
    public static class XApiTeamLookup
    {
        /// <summary>
        /// The team an xAPI statement names for its actor: the actor's own team in the evaluation, preferring
        /// <paramref name="preferredTeamId"/> (the team that owns what changed) for an actor on several.
        /// <see cref="Guid.Empty"/>, which leaves the team off the statement, for an actor on none of the
        /// evaluation's teams, such as an administrator or an observer.
        /// </summary>
        public static async Task<Guid> GetXApiTeamIdAsync(this CiteContext context, Guid userId, Guid? evaluationId, Guid? preferredTeamId, CancellationToken ct)
        {
            return await context.TeamMemberships
                .Where(m => m.UserId == userId && m.Team.EvaluationId == evaluationId)
                .OrderByDescending(m => m.TeamId == preferredTeamId)
                .ThenBy(m => m.TeamId)
                .Select(m => m.TeamId)
                .FirstOrDefaultAsync(ct);
        }
    }
}
