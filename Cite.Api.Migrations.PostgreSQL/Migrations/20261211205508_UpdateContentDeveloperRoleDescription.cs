// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

﻿using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cite.Api.Migrations.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class UpdateContentDeveloperRoleDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only rows that still have the seeded text, so a description an
            // administrator changed is left alone.
            migrationBuilder.Sql(
                "UPDATE system_roles SET description = 'Can create, view, edit, and manage all Evaluations and Scoring Models.' " +
                "WHERE id = 'd80b73c3-95d7-4468-8650-c62bbd082507' AND description = 'Can create and manage their own Evaluations and Scoring Models.';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only rows that still have the seeded text, so a description an
            // administrator changed is left alone.
            migrationBuilder.Sql(
                "UPDATE system_roles SET description = 'Can create and manage their own Evaluations and Scoring Models.' " +
                "WHERE id = 'd80b73c3-95d7-4468-8650-c62bbd082507' AND description = 'Can create, view, edit, and manage all Evaluations and Scoring Models.';");
        }
    }
}
