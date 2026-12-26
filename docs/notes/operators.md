# Operators

Operators are modeled:

```sql
CREATE OPERATOR name (LEFTARG, RIGHTARG, FUNCTION | PROCEDURE, COMMUTATOR, NEGATOR, RESTRICT, JOIN, HASHES, MERGES);
```

An operator is identified by its schema, its name, and its two operand types (`integer` and `pg_catalog.int4` are one; a prefix operator has one
operand), so `===` can be defined for several pairs. `init` writes each one to `Schema/<schema>/Operator/`, named by its symbols spelled out (`===` is
`eq_eq_eq`) and its operands.

## Comparing and changing

An operator is deployed after the function and the types it uses, read back from `pg_operator`, and compared by its function, commutator, negator,
estimators, and flags. PostgreSQL links a commutator and a negator both ways, so naming the link on one operator is enough: the other is compared with it
too.

- A modified operator is dropped and created again.
- Removing one is a destructive change, so `publish --execute` refuses it without `--allow-destructive`.

## What uses an operator

What uses an operator (a view, a column default or generation expression, a partition key, a `CHECK`, an exclusion constraint's elements or `WHERE`, an
index predicate or key expression, a domain `CHECK` or `DEFAULT`, a policy, a trigger `WHEN`, a statistics expression, a SQL function's or procedure's
body, a routine parameter's `DEFAULT`) is created after it, whatever order the files are in. When the operator has to be dropped and created again, the objects PostgreSQL records as
using it are taken off first and put back after: a default and a domain `CHECK` are detached and reattached, and a view, an index, and a `CHECK` are
dropped and recreated.

A `PL/pgSQL` body is not read for operators: PostgreSQL does not check it when the routine is created.

### Which operator a use is

A use is matched by its operand types where they are known, as PostgreSQL resolves it: a cast (`$1::int8`), a typed literal (`int8 '5'`), a number
(`int4`, or `int8` or `numeric` when it is larger) or `true`/`false`, a column of the table the expression is on (`n`, `NEW.n`), a column of a table a
query reads, a routine's parameter (`$1`, or by name), and a domain `CHECK`'s `VALUE`. A quoted string (`'a'`) takes the other operand's type.

An unqualified operator name is looked for along the search path, and one in an earlier schema hides one of the same name and operand types in a later schema,
as in PostgreSQL. An operand's type keeps the schema it was written with: a column of `public.mood` is that type, even when another schema earlier on the path
has a `mood`.

- An operator that takes exactly those types is the one used, and a built-in one wins over the project's: in `$1::int8 < $2::int8`, `<` is
  PostgreSQL's, not a project `<` on a domain over `int8`, so it adds no dependency.
- A domain's value is then taken as its base type: an operator on the base type wins over one reached by a conversion.
- Otherwise every operator of the name the operands could reach is used. Only a project type on one side, with no project cast between the two, is
  certainly not reached; a built-in type may be converted to another implicitly, so that operator is kept.
- A prefix use (`~~~ x`) is only a prefix operator.
- A schema-qualified `OPERATOR(app.<)` never reaches a built-in operator, so it keeps its dependency unless the operand types rule it out.

Where an operand's type is not known (a function call, another operator, a subquery, a column of a view or a `WITH` query, an unqualified name more than
one table could have), or the form takes more than one value on a side (`IN (...)`, `= ANY (array)`), every operator of the name in reach is used, as
before: an extra dependency only fixes an order, while a missing one would break it. An aggregate's `SORTOP` is matched with the aggregate's argument
type on both sides, and a `::regoperator` literal by its name.

An operator's own functions (`FUNCTION` or `PROCEDURE`, `RESTRICT`, `JOIN`) are created before it and never depend on it, whatever their bodies use.

## Not the project's, and not modeled

- The operators PostgreSQL ships, one an extension owns, and the shell operator PostgreSQL makes for a commutator or negator that was never defined are
  left alone. When `schemas` is set, only the operators in one of those schemas are managed.
- `DROP OPERATOR`, `ALTER OPERATOR`, `COMMENT ON OPERATOR`, and operator classes and families are warned about and ignored.

---

[All notes](README.md) · [Commands](../commands.md) · [README](../../README.md)
