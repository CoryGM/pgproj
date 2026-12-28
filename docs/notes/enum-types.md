# Enum types

An enum type is compared by its labels, in order. How `publish` makes a change depends on what changed, because PostgreSQL can add a label and rename one
in place, but cannot remove one or change their order.

| Change | What `publish` does |
|---|---|
| A label added, anywhere | `ALTER TYPE ... ADD VALUE`, with `BEFORE` or `AFTER` when it is not last. In place. |
| A label renamed, with an annotation (below) | `ALTER TYPE ... RENAME VALUE 'old' TO 'new'`. In place; every row keeps its value under the new name. |
| A label removed, or the labels reordered, on a type no column uses | The type is dropped and created again. |
| A label removed, or the labels reordered, on a type columns use | The type is rebuilt under its columns (below). A removed label needs `--allow-destructive`; a reorder does not. |

## Renaming a label

hkmast cannot tell a renamed label from one removed and another added, and does not guess. Say so above the `CREATE TYPE`, one line per label:

```sql
-- @renamed-label: glad -> happy
-- @renamed-label: 'on hold' -> 'paused'
CREATE TYPE app.mood AS ENUM ('sad', 'happy', 'paused');
```

A label is written as it is, or in single quotes when it has a space or another special character (a quote inside doubled). Labels are exact, as PostgreSQL
compares them. Once the database has the new label, the annotation is nothing to do, so it can stay; it is never compared.

Without the annotation, `glad` to `happy` is a removal and an addition: the type is rebuilt, and a row that holds `glad` stops the publish.

## Rebuilding a type under its columns

PostgreSQL has no `ALTER TYPE ... DROP VALUE`, and will not drop a type a column uses. So for a label removed or reordered, `publish` does this in its
transaction:

```sql
ALTER TYPE "app"."mood" RENAME TO "mood_hkmast_old";
CREATE TYPE "app"."mood" AS ENUM ('sad', 'happy');
-- for each column that uses the type (its default dropped first and set again after):
ALTER TABLE "app"."visits" ALTER COLUMN "mood" TYPE "app"."mood" USING "mood"::text::"app"."mood";
DROP TYPE "app"."mood_hkmast_old";
```

- An array column moves the same way (`USING col::text[]::app.mood[]`).
- A view on the column, a `CHECK` that names it, and an index with a predicate or an expression on it are dropped first and created again after, because
  they compare the column with the old type's labels. A plain index or key on the column is rebuilt by PostgreSQL as the column changes.
- Changing a column's type rewrites its table under an `ACCESS EXCLUSIVE` lock, which blocks reads and writes for as long as it takes; `publish` warns
  about each table before anything runs ([Locks and large tables](locks.md)). `--concurrently` does not help here.
- The owner the project states for the type is set on the new one.
- A row that holds a removed label cannot be moved. The publish stops and is rolled back, nothing applied:
  `the column app.visits.mood holds a label the enum type app.mood no longer has, so the type was not rebuilt`. Change or delete those rows first (a
  pre-deploy script can: `UPDATE app.visits SET mood = 'sad' WHERE mood = 'ok';`), or keep the label.

A column the project moves off the type in the same publish (to another enum, say) is moved straight to its new type, not into the rebuilt one first, so
a row holding a label the rebuilt type drops but the new type has comes through.

A column of another type whose default names the enum (`note text DEFAULT 'sad'::app.mood`) is not moved: it keeps its type and its rows, and only its
default is dropped before the rebuild and set again after it, so the old type can be dropped. A type that only such a default uses is rebuilt the same way.

A column of the type that the same publish drops is not moved: it is dropped during the rebuild, before the old type, so a row holding a removed label
does not stop the publish. Dropping it still needs `--allow-destructive`. A column the project renames (`-- @renamed-from:`) is moved like any other.

The type is not rebuilt, and `publish` refuses the change, naming why, when a domain over it, a composite type with a field of it, a routine with it in its
signature or its SQL body (a PL/pgSQL body is not read for this), a partition key, or a partition or inheritance child's column uses it. Make that change by hand, the same way.

## Moving a column to another enum type

PostgreSQL has no cast from one enum type to another, so a column moved from one to another (`mood` to `feeling`, `"Mood"` to `mood`, `app.mood` to
`archive.mood`) goes through its text:

```sql
ALTER TABLE "app"."visits" ALTER COLUMN "mood" DROP DEFAULT;
ALTER TABLE "app"."visits" ALTER COLUMN "mood" TYPE app.feeling USING "mood"::text::app.feeling;
ALTER TABLE "app"."visits" ALTER COLUMN "mood" SET DEFAULT 'happy';
```

- The same holds when either side is a domain over an enum (`mood` to `d_feeling`, `d_mood` to `feeling`), through any number of domains, and for an array of
  either (`USING "moods"::text[]::app.feeling[]`).
- The column's default has no cast either: it is dropped before the move and the project's is set after it.
- It is a type change, so it waits for `--allow-destructive`. A row that holds a label the new type does not have stops the publish
  (`invalid input value for enum app.feeling: "ok"`), and nothing is applied. Change or delete those rows first (a pre-deploy script can), or add the label.
- A move between a type and a domain over it (`mood` to `d_mood`), and a move to or from text, have a cast of their own and keep it (`USING "mood"::d_mood`).
- A column moved from one range type to another (`int4range` to `int8range`, to or from a range type of your own, an array of them, one multirange to
  another) goes through text the same way: PostgreSQL has no cast between range types either, and a bound the new type cannot read (`1.5` for
  `int4range`) stops the publish.
- A column moved from one composite type to another is not: through text the fields would be matched by position, not by name. It is rebuilt by field
  name instead ([composite types](composite-types.md#moving-a-column-to-another-composite-type)).
