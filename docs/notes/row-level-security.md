# Row-level security policies

Row-level security policies (`CREATE POLICY`) are compared by their command (`SELECT`, `INSERT`, `UPDATE`, `DELETE`, or `ALL`), their `PERMISSIVE` or
`RESTRICTIVE` kind, their role list, and their `USING` and `WITH CHECK` expressions. A policy belongs to its table, as a trigger or a constraint does:
the same policy name can exist on two tables, and a policy may have the name of a trigger or a constraint of its own table.

## Roles

A policy with no `TO` clause is for `PUBLIC`, as in PostgreSQL. The role list names roles (or `PUBLIC`): `current_user`, `current_role` and
`session_user` mean whoever runs `publish`, not a role the project states, so `build` refuses a policy that names one, alone or in a list, with an error
on the word, and `diff` and `publish` stop before they read or change the database:

```
sql/policies.sql:3:41-3:53: [Error] The policy own_rows on app.orders is for current_user, which names whoever runs publish, not a fixed role, so pgproj refuses it; name the role instead (TO role_name).
```

Write the role's name instead, `TO app_user`. A role is compared by its name; the order of the list does not matter.

## Comparing the expressions

A policy's `USING` and `WITH CHECK` are compared as PostgreSQL prints them: a project policy that also exists in the database is put in place of the live
one inside a transaction that is always rolled back, and `pg_get_expr` is read back. So a subquery written `(SELECT t.c <= m.c1 FROM public.m)` is the
same policy the server prints as `( SELECT (t.c <= m.c1) FROM m)`.

Replacing the policy locks its table for that moment, waiting at most `--lock-timeout` (2 seconds when not given;
[Locks `diff` takes](locks.md#locks-diff-takes)). A role that does not own the table, a policy that uses something the publish has yet to create, or a
table that stays locked by others for longer, is compared by its canonical text instead.

## Changing a policy

- Any change but its comment is deployed by dropping and recreating the policy, since `ALTER POLICY` cannot change the command or the
  `PERMISSIVE`/`RESTRICTIVE` kind.
- A change to only the comment is `COMMENT ON POLICY`, in place, and a recreated policy gets its comment back.
- A `USING` or `WITH CHECK` that is a subquery, `WITH CHECK ((SELECT ...))`, is deployed with its own parentheses inside the clause's.
- `ALTER TABLE ... ENABLE | DISABLE | FORCE | NO FORCE ROW LEVEL SECURITY` are applied as in-place `ALTER TABLE` statements.

## Limits

- `ALTER POLICY ... RENAME TO` and a `DROP POLICY` in the project are not modeled: a renamed or removed policy is one whose `CREATE POLICY` no longer
  appears, as for every other kind of object except a column ([Renaming columns](../renaming-columns.md)).
- A policy on a table an extension owns belongs to the extension and is left alone.
- A policy for `current_user`, `current_role` or `session_user` is refused ([Roles](#roles)).

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
