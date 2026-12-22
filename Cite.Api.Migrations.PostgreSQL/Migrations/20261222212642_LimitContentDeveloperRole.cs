// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cite.Api.Migrations.PostgreSQL.Migrations
{
    /// <inheritdoc />
    public partial class LimitContentDeveloperRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only a role that still has the seeded permissions, in any order, so one an administrator
            // changed is left alone.
            migrationBuilder.Sql(
                "UPDATE system_roles SET permissions = ARRAY[0, 1, 4, 12, 14] " +
                "WHERE id = 'd80b73c3-95d7-4468-8650-c62bbd082507' AND NOT all_permissions " +
                "AND permissions @> ARRAY[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 14] AND permissions <@ ARRAY[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 14];");

            // A scoring model's creator is now its Owner. Give that to the creators of the existing ones, who
            // could edit them only through the role's system permissions. A membership a creator already has is kept.
            migrationBuilder.Sql(
                "INSERT INTO scoring_model_memberships (scoring_model_id, user_id, role_id) " +
                "SELECT sm.id, sm.created_by, '1a3f26cd-9d99-4b98-b914-12931e786199' " +
                "FROM scoring_models sm JOIN users u ON u.id = sm.created_by " +
                "WHERE NOT EXISTS (SELECT 1 FROM scoring_model_memberships m " +
                "WHERE m.scoring_model_id = sm.id AND m.user_id = sm.created_by);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The Owner memberships stay: they can't be told from ones given by hand.
            // Only a role that still has the seeded permissions, in any order, so one an administrator
            // changed is left alone.
            migrationBuilder.Sql(
                "UPDATE system_roles SET permissions = ARRAY[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 14] " +
                "WHERE id = 'd80b73c3-95d7-4468-8650-c62bbd082507' AND NOT all_permissions " +
                "AND permissions @> ARRAY[0, 1, 4, 12, 14] AND permissions <@ ARRAY[0, 1, 4, 12, 14];");
        }
    }
}
