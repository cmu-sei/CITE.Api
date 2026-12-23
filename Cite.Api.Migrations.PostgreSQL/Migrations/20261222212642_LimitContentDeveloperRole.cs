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

            // The same for evaluations: those made before creators became Owners, or copied or uploaded before 1.10.3.
            migrationBuilder.Sql(
                "INSERT INTO evaluation_memberships (evaluation_id, user_id, role_id) " +
                "SELECT e.id, e.created_by, '1a3f26cd-9d99-4b98-b914-12931e78619a' " +
                "FROM evaluations e JOIN users u ON u.id = e.created_by " +
                "WHERE NOT EXISTS (SELECT 1 FROM evaluation_memberships m " +
                "WHERE m.evaluation_id = e.id AND m.user_id = e.created_by);");

            // The roles and groups migration made some team members Observers or Advancers of their evaluation. A
            // creator among them has only that, so it becomes Owner, which includes what the two roles allow. That also
            // raises a creator someone gave one of the two roles by hand: the two can't be told apart.
            migrationBuilder.Sql(
                "UPDATE evaluation_memberships m SET role_id = '1a3f26cd-9d99-4b98-b914-12931e78619a' " +
                "FROM evaluations e WHERE m.evaluation_id = e.id AND m.user_id = e.created_by " +
                "AND m.role_id IN ('39aa296e-05ba-4fb0-8d74-c92cf3354c61', 'c1e1731c-d44a-4b6b-abc1-2e3626798304');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The role keeps the permissions it has. A role the upgrade limited can't be told from one an administrator
            // had already limited the same way, and giving that one the old permissions would widen it.
            // The Owner memberships stay too: they can't be told from ones given by hand.
        }
    }
}
