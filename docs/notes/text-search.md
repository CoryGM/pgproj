# Text search

Text search dictionaries and configurations are modeled:

```sql
CREATE TEXT SEARCH DICTIONARY name (TEMPLATE = template, option = value, ...);
CREATE TEXT SEARCH CONFIGURATION name (PARSER = parser | COPY = configuration);
ALTER TEXT SEARCH CONFIGURATION name ADD | ALTER | DROP MAPPING FOR token_types [WITH dictionaries];
ALTER TEXT SEARCH DICTIONARY name (option = value, option);   -- an option written without a value is removed
```

The object of an `ALTER` written without a schema is found along the project's `searchPath`, as PostgreSQL finds it. So are a mapping's dictionaries and the
configuration in `COPY = ...`, whatever schema the configuration itself is in: `WITH di` is the `di` of the path's first schema that has one, and `build` reports an error when
the project's `di` is only in a schema off the path. PostgreSQL's own (`simple`, `english_stem`) come first, unless the path names `pg_catalog` later.

A dictionary needs its `TEMPLATE`, as PostgreSQL does: `build` reports one without it as an error.

## Order

They are deployed in order, whatever order the files are in: dictionaries, then the configurations that map them, then whatever names a configuration by
a string (`to_tsvector('app.my_cfg', body)`, `'app.my_cfg'::regconfig`) in an index, a default or generated column, a partition key, a `CHECK` or
exclusion constraint, a domain's `CHECK` or `DEFAULT`, a statistics expression, a view, a rule, a routine body or parameter default, a trigger condition,
or a policy. That last link is found by reading each string literal as PostgreSQL reads a `regconfig`, a possibly qualified identifier (an unquoted part folds to
lower case, so `'app.My_Cfg'` is `app.my_cfg`, and a quoted part keeps its case, so `'app."My_Cfg"'` is `app.My_Cfg`), and matching it exactly with a
configuration the project declares; a name without a schema is found along the `searchPath`.

## Comparing and changing

They are read back from `pg_ts_dict`, `pg_ts_config`, and `pg_ts_config_map` and compared: a dictionary by its template and options, a configuration by
its parser and, for each token type, the dictionaries tried in order.

- A dictionary's options and a configuration's mappings change in place.
- A changed template or parser is a drop and a create, after which the object's owner and comment are set again (its own `OWNER TO` does not count as a
  use). PostgreSQL refuses the drop while anything uses the object, so `publish --execute` stops and names it. Create it under a new name, move what
  uses it, and drop the old one.
- A configuration made with `COPY` starts with the source's mappings, which are not known without the server, so only the token types the project
  states are compared (the rest of the copy is not checked). A token type the project drops from a copy is written `DROP MAPPING IF EXISTS`.
- A removed dictionary or configuration is dropped; that is not a destructive change.
- The owner (`ALTER TEXT SEARCH DICTIONARY | CONFIGURATION ... OWNER TO`) and the comment (`COMMENT ON TEXT SEARCH DICTIONARY | CONFIGURATION`) are
  modeled, and written by `init` beside the object.

## `init`

`init` writes each one to `Schema/<schema>/TextSearchDictionary/<name>.sql` and `Schema/<schema>/TextSearchConfiguration/<name>.sql`, a configuration
as its parser and one mapping per token type (never as a copy). The objects PostgreSQL ships and those an extension owns are left alone; when `schemas`
is set, only the ones in one of those schemas are managed.

## Not modeled

Text search parsers and templates (compiled code), and the `ALTER TEXT SEARCH CONFIGURATION ... REPLACE` forms, are warned about and ignored.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
