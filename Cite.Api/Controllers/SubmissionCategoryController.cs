// Copyright 2022 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license, please see LICENSE.md in the project root for license information or contact permission@sei.cmu.edu for full terms.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Cite.Api.Data.Enumerations;
using Cite.Api.Infrastructure.Authorization;
using Cite.Api.Infrastructure.Extensions;
using Cite.Api.Infrastructure.Exceptions;
using Cite.Api.Infrastructure.QueryParameters;
using Cite.Api.Services;
using Cite.Api.ViewModels;
using Swashbuckle.AspNetCore.Annotations;

namespace Cite.Api.Controllers
{
    public class SubmissionCategoryController : BaseController
    {
        private readonly ISubmissionCategoryService _submissionCategoryService;
        private readonly ICiteAuthorizationService _authorizationService;
        private readonly ISubmissionService _submissionService;
        private readonly IObserverNamesService _observerNamesService;

        public SubmissionCategoryController(ISubmissionCategoryService submissionCategoryService, ICiteAuthorizationService authorizationService, ISubmissionService submissionService, IObserverNamesService observerNamesService)
        {
            _submissionCategoryService = submissionCategoryService;
            _authorizationService = authorizationService;
            _submissionService = submissionService;
            _observerNamesService = observerNamesService;
        }

        /// <summary>
        /// Gets SubmissionCategories for the designated Submission
        /// </summary>
        /// <remarks>
        /// Returns a list of SubmissionCategories for the Submission.
        /// </remarks>
        /// <param name="submissionId">The ID of the Submission</param>
        /// <param name="ct"></param>
        /// <returns></returns>
        [HttpGet("submission/{submissionId}/submissionCategories")]
        [ProducesResponseType(typeof(IEnumerable<SubmissionCategory>), (int)HttpStatusCode.OK)]
        [SwaggerOperation(OperationId = "getSubmissionCategoriesBySubmissionId")]
        public async Task<IActionResult> GetForSubmission(Guid submissionId, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<Submission>(submissionId, [SystemPermission.ViewEvaluations, SystemPermission.ObserveEvaluations], [EvaluationPermission.ObserveEvaluation], ct) &&
                !await _submissionService.HasSpecificPermission<Submission>(submissionId, SpecificPermission.View, ct))
                throw new ForbiddenException();

            var names = await _observerNamesService.GetSubmissionNamesAsync<Submission>(submissionId, ct);
            if (names == SubmissionNames.Withheld)
                throw new ForbiddenException(ObserverNamesService.WithheldMessage);

            var list = await _submissionCategoryService.GetForSubmissionAsync(submissionId, ct);
            if (names == SubmissionNames.Hidden)
                list = list.Select(x => ObserverNamesService.WithoutNames(x)).ToList();

            return Ok(list);
        }

        /// <summary>
        /// Gets a specific SubmissionCategory by id
        /// </summary>
        /// <remarks>
        /// Returns the SubmissionCategory with the id specified
        /// </remarks>
        /// <param name="id">The id of the SubmissionCategory</param>
        /// <param name="ct"></param>
        /// <returns></returns>
        [HttpGet("submissionCategories/{id}")]
        [ProducesResponseType(typeof(SubmissionCategory), (int)HttpStatusCode.OK)]
        [SwaggerOperation(OperationId = "getSubmissionCategory")]
        public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<SubmissionCategory>(id, [SystemPermission.ViewEvaluations, SystemPermission.ObserveEvaluations], [EvaluationPermission.ObserveEvaluation], ct) &&
                !await _submissionService.HasSpecificPermission<SubmissionCategory>(id, SpecificPermission.View, ct))
                throw new ForbiddenException();

            var names = await _observerNamesService.GetSubmissionNamesAsync<SubmissionCategory>(id, ct);
            if (names == SubmissionNames.Withheld)
                throw new ForbiddenException(ObserverNamesService.WithheldMessage);

            var submissionCategory = await _submissionCategoryService.GetAsync(id, ct);
            if (submissionCategory == null)
                throw new EntityNotFoundException<SubmissionCategory>();

            return Ok(names == SubmissionNames.Hidden ? ObserverNamesService.WithoutNames(submissionCategory) : submissionCategory);
        }

        /// <summary>
        /// Creates a new SubmissionCategory
        /// </summary>
        /// <remarks>
        /// Creates a new SubmissionCategory with the attributes specified
        /// <para />
        /// Requires the EditEvaluations permission, or EditEvaluation on the Evaluation
        /// </remarks>
        /// <param name="submissionCategory">The data used to create the SubmissionCategory</param>
        /// <param name="ct"></param>
        [HttpPost("submissionCategories")]
        [ProducesResponseType(typeof(SubmissionCategory), (int)HttpStatusCode.Created)]
        [SwaggerOperation(OperationId = "createSubmissionCategory")]
        public async Task<IActionResult> Create([FromBody] SubmissionCategory submissionCategory, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<Submission>(submissionCategory.SubmissionId, [SystemPermission.EditEvaluations], [EvaluationPermission.EditEvaluation], ct))
                throw new ForbiddenException();

            var createdSubmissionCategory = await _submissionCategoryService.CreateAsync(submissionCategory, ct);
            return CreatedAtAction(nameof(this.Get), new { id = createdSubmissionCategory.Id }, createdSubmissionCategory);
        }

        /// <summary>
        /// Updates a  SubmissionCategory
        /// </summary>
        /// <remarks>
        /// Updates a SubmissionCategory with the attributes specified.
        /// The ID from the route MUST MATCH the ID contained in the submissionCategory parameter
        /// <para />
        /// Requires the EditEvaluations permission, or EditEvaluation on the Evaluation
        /// </remarks>
        /// <param name="id">The Id of the SubmissionCategory to update</param>
        /// <param name="submissionCategory">The updated SubmissionCategory values</param>
        /// <param name="ct"></param>
        [HttpPut("submissionCategories/{id}")]
        [ProducesResponseType(typeof(SubmissionCategory), (int)HttpStatusCode.OK)]
        [SwaggerOperation(OperationId = "updateSubmissionCategory")]
        public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateSubmissionCategoryRequest submissionCategory, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<SubmissionCategory>(id, [SystemPermission.EditEvaluations], [EvaluationPermission.EditEvaluation], ct))
                throw new ForbiddenException();

            var updatedSubmissionCategory = await _submissionCategoryService.UpdateAsync(id, submissionCategory, ct);
            return Ok(updatedSubmissionCategory);
        }

        /// <summary>
        /// Deletes a  SubmissionCategory
        /// </summary>
        /// <remarks>
        /// Deletes a  SubmissionCategory with the specified id
        /// <para />
        /// Requires the EditEvaluations permission, or EditEvaluation on the Evaluation
        /// </remarks>
        /// <param name="id">The id of the SubmissionCategory to delete</param>
        /// <param name="ct"></param>
        [HttpDelete("submissionCategories/{id}")]
        [ProducesResponseType((int)HttpStatusCode.NoContent)]
        [SwaggerOperation(OperationId = "deleteSubmissionCategory")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            if (!await _authorizationService.AuthorizeAsync<SubmissionCategory>(id, [SystemPermission.EditEvaluations], [EvaluationPermission.EditEvaluation], ct))
                throw new ForbiddenException();

            await _submissionCategoryService.DeleteAsync(id, ct);
            return NoContent();
        }

    }
}
