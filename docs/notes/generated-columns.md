# Generated columns

Generated columns: `GENERATED ALWAYS AS (expression) STORED` (or `VIRTUAL`, PostgreSQL 18) is created with its expression, and a change to the expression, or between stored and virtual, re-adds the column (its values are derived). A generated column that becomes ordinary keeps its values (`DROP EXPRESSION`; a virtual one is made a stored one first, which computes them and rewrites the table). An ordinary column that becomes generated cannot be converted without losing what it holds, so the script says so and `publish --execute` refuses it.

PostgreSQL cannot change the type of a column a generated column uses (`cannot alter type of a column used by a generated column`). So when a column
changes type (`n integer` to `n bigint` under `g integer GENERATED ALWAYS AS (n * 2) STORED`), `publish` refuses before anything runs, naming the generated
column, also when the generated column changes type in the same publish (`g bigint`). Remove the generated column in one publish, make the change, and add
it back in the next. A generated column whose expression changes in the same publish (`n * 3`), or that the publish drops, is out of the way: it is dropped
(and added again, computed from the column's new type), and the column is retyped. One that becomes ordinary in the same publish is out of the way
too: it stops being generated first, and keeps its values.

The same goes for a column the publish drops: the generated column that uses it is dropped, dropped and added again, or made ordinary first. One the project
leaves as it is cannot work without the column, so `publish` refuses. Both also hold for a column of a parent table that an
`INHERITS` child's generated column uses, except when the publish renames the generated column too: PostgreSQL then refuses it.

PostgreSQL drops a column's indexes, constraints, and extended statistics with the column. So when a generated column is dropped and added again (a virtual one that becomes ordinary too), `publish`
drops each one that uses it first and creates it again after, with the foreign keys that reference it, and gives the privileges on the column again. The
indexes are built, and the constraints checked, over the whole table.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
