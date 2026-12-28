# Owners

An object's owner is stated with `ALTER ... OWNER TO`, for these kinds: `TABLE`, `VIEW`, `MATERIALIZED VIEW`, `SEQUENCE`, `FUNCTION`, `PROCEDURE`,
`AGGREGATE`, `OPERATOR`, `TYPE`, `DOMAIN`, `SCHEMA`, `EVENT TRIGGER`, `PUBLICATION`, `COLLATION`, `STATISTICS`, `TEXT SEARCH DICTIONARY`, and
`TEXT SEARCH CONFIGURATION`. A schema's owner can also be stated with `CREATE SCHEMA name AUTHORIZATION role`.

```sql
ALTER TABLE app.orders OWNER TO app_owner;
```

The owner is applied after the object is created, read back from the catalogs, and compared: `diff` reports an object whose owner differs from the one
stated.

An object written without a schema is the one the project's `searchPath` finds, as in PostgreSQL. An operator is found by its name and operand types together, and a
routine named with its argument types by its name and those: `f(integer)` in a later schema is found when an earlier one has only `f(text)`. The types are looked up
along the path too.

An `ALTER ... OWNER TO` for an object the project does not declare is a warning, and the owner is ignored. A function, procedure, or aggregate named with
argument types is found by exactly those types, as PostgreSQL finds it (`int4` is `integer`, but `app.mood` is not `app."Mood"`): when the project declares a
routine of that name but none with those types, `build` reports an error, since PostgreSQL would refuse the statement. One named without argument types must be the only routine of its kind and name in its schema, or, written without
a schema too, on the whole `searchPath`; `build` reports an error when it is not.

## A project states the owners it chooses

**An object whose owner the project does not state is not compared**, and is created owned by the role that deploys. So that this is not silent, once a
project states any owner, `build`, `diff`, and `publish` say how many objects state none:

```text
23 objects state no owner (ALTER ... OWNER TO); their owners are not compared.
```

`excludeOwners` in `hkmast.json` (overridable per run with `--exclude-owners`, in either direction) leaves owners out on both sides, for a project that
runs against databases whose roles are named differently ([Excluding grants and owners](excluding-grants-and-owners.md)).

## Changing an owner

- Changing the owner of an existing object takes the old owner's privileges away, so `publish --execute` refuses it unless `--allow-destructive` is
  given, naming the old and the new owner. Setting the owner of a new object is not destructive.
- An object that `publish` drops and creates again (a view rebuilt around a column change, for one) is given the owner the project states.
- The role must exist ([Roles](roles.md)). PostgreSQL itself requires an event trigger's owner to be a superuser.

## Granting to the owner

An owner has every privilege on its own objects, so a `GRANT` to it is not needed, and `init` does not write one. A project may state it: it is in effect as long
as the owner has the privilege, and is made again if it was revoked from the owner, or when the publish gives the object to another role.

## Sequences a column owns

The owner of a sequence a column owns follows the column's table, so `init` does not write one, and PostgreSQL refuses a project that states one. The
sequence is handed to its column (`ALTER SEQUENCE ... OWNED BY`) before the first owner statement, because PostgreSQL refuses it once the table and the
sequence have different owners.

## Not modeled

`OWNER TO CURRENT_USER`, an index's owner (it follows its table), and the owner of a kind of object hkmast does not model (a
language, a conversion, ...) are each reported as not modeled.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
