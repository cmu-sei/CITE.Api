As of version 1.9.0, CITE transitioned to a new permissions model, allowing for more granular access control to different features of the application. This document will detail how the new system works.

# Permissions

Access to features of CITE are governed by sets of Permissions. Permissions can apply globally or on a per ScoringModel, Evaluation, or Team basis. Examples of global Permissions are:

- CreateScoringModels - Allows creation of new ScoringModels
- ViewEvaluations - Allows viewing all Evaluations and their Users and Groups
- ManageUsers - Allows for making changes to Users.

The Administration area now can be accessed by any User with View or Manage Permission to an Administration function (e.g. ViewScoringModels, ManageGroups, etc), but only the areas they have Permissions for will be accessible in the sidebar menu.

There are many more Permissions available. They can be viewed by going to the new Roles section of the Administration area.

# Roles

Permissions can be applied to Users by grouping them into Roles. There are two types of Roles in CITE:

- System Roles - Each User can have a System Role applied to them that gives global Permissions across all of CITE. The three default System Roles are:

  - Administrator - Has all Permissions within the system.
  - Content Developer - Has the `CreateScoringModels`, `ViewScoringModels`, `CreateEvaluations`, `ViewRoles`, and `ViewGroups` Permissions. The User who creates a ScoringModel or Evaluation is given the Owner Role on it, so Users in this Role can create ScoringModels and Evaluations and manage their own, but not other Users' unless they are added as members. They can view every ScoringModel, because an Evaluation is created from one. They can't change global settings.
  - Observer - Has every View Permission, such as `ViewScoringModels` and `ViewEvaluations`. Users in this role can view all ScoringModels and Evaluations, but cannot make any changes.

  These are the seeded defaults. Users with the `ManageRoles` Permission can change the Permissions of the Content Developer and Observer Roles.

  Custom System Roles can be created by Users with the `ManageRoles` Permission that include whatever Permissions are desired for that Role. This can be done in the Roles section of the Administration area.

A User can be assigned a Role in the Users section of the Administration area.

Roles can also optionally be integrated with your Identity Provider. See Identity Provider Integration below.

# Seed Data

The SeedData section of appsettings.json has been changed to support the new model. You can now use this section to add Roles and Users on application startup. See appsettings.json for examples.

SeedData will only add objects if they do not exist. It will not modify existing Roles and Users so as not to undo changes made in the application on every restart. It will re-create objects if they are deleted in the application, so be sure to remove them from SeedData if they are no longer wanted.

# Identity Provider Integration

Roles can optionally be integrated with the Identity Provider that is being used to authenticate to CITE. There are new settings under `ClaimsTransformation` to configure this integration. See appsettings.json. This integration is compatible with any Identity Provider that is capable of putting Roles into the auth token.

## Roles

If enabled, Roles from the User's auth token will be applied as if the Role was set on the User directly in CITE. The Role must exist in CITE and the name of the Role in the token must match exactly with the name of the Role in the token.

- UseRolesFromIdp: If true, Roles from the User's auth token will be used. Defaults to true.
- RolesClaimPath: The path within the User's auth token to look for Roles. Defaults to Keycloak's default value of `realm_access.roles`.

  Example: If the defaults are set, CITE will apply the `Content Developer` Role to a User whose token contains the following:

```json
  realm_access {
    roles: [
        "Content Developer"
    ]
  }
```

If multiple Roles are present in the token, or if one Role is in the token and one Role is set directly on the User in CITE, the Permissions of all of the Roles will be combined.

## Keycloak

If you are using Keycloak as your Identity Provider, Roles should work by default if you have not changed the default `RolesClaimPath`. You may need to adjust this value if your Keycloak is configured to put Roles in a different location within the token.

# Migration

## Upgrading from 1.14.1 or earlier

The upgrade limits the `Content Developer` Role to the User's own ScoringModels and Evaluations:

- The Role loses `EditScoringModels`, `ManageScoringModels`, `ViewEvaluations`, `EditEvaluations`, `ManageEvaluations`, `ExecuteEvaluations` and `ObserveEvaluations`. It can still view every ScoringModel, because Evaluations are created from them. If its Permissions were changed on the Roles page, the Role is left as it is.
- The User who created an existing ScoringModel or Evaluation is given the Owner Role on it, unless they already have a membership of their own. This also adds back a creator whose membership was removed.
- A creator who is an Observer or Advancer of their Evaluation becomes its Owner.
- Reverting the upgrade doesn't give the Role its old Permissions back.

To keep the old access, add the Permissions back to the Role on the Roles page of the Administration area, or give the Users a custom Role.

## Upgrading from a version prior to 1.9.0

When moving from a version prior to 1.9.0, the database will be migrated from the old Permissions system to the new one. The end result should be no change in access to any existing Users, except that the changes in the section above also apply.

- Any existing Users with the old `SystemAdmin` Permission will be migrated to the new `Administrator` Role
- Any existing Users with the old `ContentDeveloper` Permissions will be migrated to the new `Content Developer` Role

Be sure to double check all of your Roles and Team Memberships once the migration is complete.
