// G-459 (package P4)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-439 and G-442: what uses a column that is dropped and added again, and what has an expression on a column whose type changes, is dropped before the table's
/// alter and created again after it, in an order PostgreSQL accepts (a child's CHECK merged with its parent's is created first); what does not, and what the publish
/// adds or removes anyway, is left to its own change.
/// </summary>
[TestClass]
public sealed class ColumnMadeAgainScriptDeployTests
{
    [TestMethod]
    [DataRow("CREATE TABLE public.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED NOT NULL, CONSTRAINT t_ck CHECK (g >= 0), CHECK (g < id + 100), CONSTRAINT t_uq UNIQUE (g));\nCREATE INDEX t_ix ON public.t (g, id);\nCREATE INDEX t_partial ON public.t (id) WHERE g > 1;\nCREATE UNIQUE INDEX t_ri ON public.t (g);\nALTER TABLE public.t REPLICA IDENTITY USING INDEX t_ri;\nCOMMENT ON INDEX public.t_ri IS 'the replica identity';\nCREATE STATISTICS public.t_st ON g, n FROM public.t;\nCREATE STATISTICS public.t_sx ON (g + 1) FROM public.t;\nCREATE TABLE public.r (g int, CONSTRAINT r_fk FOREIGN KEY (g) REFERENCES public.t (g));\nCREATE TABLE public.p (id int NOT NULL, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT p_ck CHECK (g > 0)) PARTITION BY LIST (id);\nCREATE INDEX p_ix ON public.p (g);\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (g, n);\nCREATE TABLE public.o (n int, id int NOT NULL, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT p_ck CHECK (g > 0), CONSTRAINT o_ck CHECK (g > 1));\nALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (3);\nGRANT SELECT (g, n) ON public.t TO pg_monitor;\n",
        "CREATE TABLE public.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED NOT NULL, CONSTRAINT t_ck CHECK (g >= 0), CHECK (g < id + 100), CONSTRAINT t_uq UNIQUE (g));\nCREATE INDEX t_ix ON public.t (g, id);\nCREATE INDEX t_partial ON public.t (id) WHERE g > 1;\nCREATE UNIQUE INDEX t_ri ON public.t (g);\nALTER TABLE public.t REPLICA IDENTITY USING INDEX t_ri;\nCOMMENT ON INDEX public.t_ri IS 'the replica identity';\nCREATE STATISTICS public.t_st ON g, n FROM public.t;\nCREATE STATISTICS public.t_sx ON (g + 1) FROM public.t;\nCREATE TABLE public.r (g int, CONSTRAINT r_fk FOREIGN KEY (g) REFERENCES public.t (g));\nCREATE TABLE public.p (id int NOT NULL, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT p_ck CHECK (g > 0)) PARTITION BY LIST (id);\nCREATE INDEX p_ix ON public.p (g);\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (g, n);\nCREATE TABLE public.o (n int, id int NOT NULL, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT p_ck CHECK (g > 0), CONSTRAINT o_ck CHECK (g > 1));\nALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (3);\nGRANT SELECT (g, n) ON public.t TO pg_monitor;",
        "DROP STATISTICS \"public\".\"t_sx\";|DROP STATISTICS \"public\".\"t_st\";|ALTER TABLE \"public\".\"o\" DROP CONSTRAINT \"o_ck\";|ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_ck\";|ALTER TABLE \"public\".\"r\" DROP CONSTRAINT \"r_fk\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_uq\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ck\";|DROP INDEX \"public\".\"c_own\";|DROP INDEX \"public\".\"p_ix\";|DROP INDEX \"public\".\"t_ri\";|DROP INDEX \"public\".\"t_partial\";|DROP INDEX \"public\".\"t_ix\";|ALTER TABLE \"public\".\"p\" DROP COLUMN \"g\";|ALTER TABLE \"public\".\"p\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"public\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"public\".\"t\" ADD COLUMN \"g\" int NOT NULL GENERATED ALWAYS AS (n * 3) STORED;|CREATE INDEX \"t_ix\" ON \"public\".\"t\" USING btree (\"g\", \"id\");|CREATE INDEX \"t_partial\" ON \"public\".\"t\" USING btree (\"id\") WHERE g > 1;|CREATE UNIQUE INDEX \"t_ri\" ON \"public\".\"t\" USING btree (\"g\");|ALTER TABLE \"public\".\"t\" REPLICA IDENTITY USING INDEX \"t_ri\";|CREATE INDEX \"p_ix\" ON \"public\".\"p\" USING btree (\"g\");|CREATE INDEX \"c_own\" ON \"public\".\"c\" USING btree (\"g\", \"n\");|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ck\"|CHECK (g >= 0) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_check\"|CHECK (g < id + 100) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_uq\"|ALTER TABLE \"public\".\"r\"|ADD CONSTRAINT \"r_fk\"|ALTER TABLE \"public\".\"p\"|ADD CONSTRAINT \"p_ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"public\".\"p\" VALIDATE CONSTRAINT \"p_ck\";|ALTER TABLE \"public\".\"o\"|ADD CONSTRAINT \"o_ck\"|CHECK (g > 1) NOT VALID;|ALTER TABLE \"public\".\"o\" VALIDATE CONSTRAINT \"o_ck\";|CREATE STATISTICS \"public\".\"t_st\" ON \"g\", \"n\" FROM \"public\".\"t\";|CREATE STATISTICS \"public\".\"t_sx\" ON (g + 1) FROM \"public\".\"t\";",
        DisplayName = "a generated column whose expression changes, with what uses it (ColumnMadeAgainEndToEndTests)")]
    [DataRow("CREATE TABLE public.t (id int, v numeric(12,2), CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v numeric(12,2), CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;\n",
        "CREATE TABLE public.t (id int, v bigint, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v bigint, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;",
        "DROP STATISTICS \"public\".\"t_st\";|ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"t_ck\";|DROP INDEX \"public\".\"c_own\";|DROP INDEX \"public\".\"p_where\";|DROP INDEX \"public\".\"t_expr\";|DROP INDEX \"public\".\"t_where\";|ALTER TABLE \"public\".\"p\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|ALTER TABLE \"public\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|CREATE INDEX \"t_where\" ON \"public\".\"t\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"t_expr\" ON \"public\".\"t\" USING btree ((v + 1));|CREATE INDEX \"p_where\" ON \"public\".\"p\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"c_own\" ON \"public\".\"c\" USING btree (\"id\", \"v\") WHERE v > 5;|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_check\"|CHECK (v < id + 100) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ex\"|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"k_ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"p\"|ADD CONSTRAINT \"p_ck\"|CHECK (v >= 0) NOT VALID;|ALTER TABLE \"public\".\"p\" VALIDATE CONSTRAINT \"p_ck\";|CREATE STATISTICS \"public\".\"t_st\" ON (v * 2) FROM \"public\".\"t\";",
        DisplayName = "numeric(12,2) to bigint (RetypedColumnExpressionEndToEndTests)")]
    [DataRow("CREATE TABLE public.t (id int, v int, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v int, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;\n",
        "CREATE TABLE public.t (id int, v bigint, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v bigint, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;",
        "DROP STATISTICS \"public\".\"t_st\";|ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"t_ck\";|DROP INDEX \"public\".\"c_own\";|DROP INDEX \"public\".\"p_where\";|DROP INDEX \"public\".\"t_expr\";|DROP INDEX \"public\".\"t_where\";|ALTER TABLE \"public\".\"p\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|ALTER TABLE \"public\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|CREATE INDEX \"t_where\" ON \"public\".\"t\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"t_expr\" ON \"public\".\"t\" USING btree ((v + 1));|CREATE INDEX \"p_where\" ON \"public\".\"p\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"c_own\" ON \"public\".\"c\" USING btree (\"id\", \"v\") WHERE v > 5;|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_check\"|CHECK (v < id + 100) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ex\"|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"k_ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"p\"|ADD CONSTRAINT \"p_ck\"|CHECK (v >= 0) NOT VALID;|ALTER TABLE \"public\".\"p\" VALIDATE CONSTRAINT \"p_ck\";|CREATE STATISTICS \"public\".\"t_st\" ON (v * 2) FROM \"public\".\"t\";",
        DisplayName = "int to bigint (RetypedColumnExpressionEndToEndTests)")]
    [DataRow("CREATE TABLE public.t (id int, v bigint, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v bigint, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;\n",
        "CREATE TABLE public.t (id int, v numeric, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),\n    CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));\nCREATE INDEX t_where ON public.t (id) WHERE v > 0;\nCREATE INDEX t_expr ON public.t ((v + 1));\nCREATE INDEX t_plain ON public.t (v);\nCREATE STATISTICS public.t_st ON (v * 2) FROM public.t;\nCREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);\nCREATE TABLE public.p (id int NOT NULL, v numeric, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);\nCREATE INDEX p_where ON public.p (id) WHERE v > 0;\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX c_own ON public.c (id, v) WHERE v > 5;",
        "DROP STATISTICS \"public\".\"t_st\";|ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"p_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"t_ck\";|DROP INDEX \"public\".\"c_own\";|DROP INDEX \"public\".\"p_where\";|DROP INDEX \"public\".\"t_expr\";|DROP INDEX \"public\".\"t_where\";|ALTER TABLE \"public\".\"p\" ALTER COLUMN \"v\" TYPE numeric USING \"v\"::numeric;|ALTER TABLE \"public\".\"t\" ALTER COLUMN \"v\" TYPE numeric USING \"v\"::numeric;|CREATE INDEX \"t_where\" ON \"public\".\"t\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"t_expr\" ON \"public\".\"t\" USING btree ((v + 1));|CREATE INDEX \"p_where\" ON \"public\".\"p\" USING btree (\"id\") WHERE v > 0;|CREATE INDEX \"c_own\" ON \"public\".\"c\" USING btree (\"id\", \"v\") WHERE v > 5;|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ck\"|CHECK (v >= 0 AND v IN (1, 2, 3)) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_check\"|CHECK (v < id + 100) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_check\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"t_ex\"|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"k_ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"k_ck\";|ALTER TABLE \"public\".\"p\"|ADD CONSTRAINT \"p_ck\"|CHECK (v >= 0) NOT VALID;|ALTER TABLE \"public\".\"p\" VALIDATE CONSTRAINT \"p_ck\";|CREATE STATISTICS \"public\".\"t_st\" ON (v * 2) FROM \"public\".\"t\";",
        DisplayName = "bigint to numeric (RetypedColumnExpressionEndToEndTests)")]
    [DataRow("CREATE TABLE public.t (d date, CONSTRAINT d_ck CHECK (d > DATE '2020-01-01'), v varchar(10), CONSTRAINT v_ck CHECK (v LIKE '1%'));",
        "CREATE TABLE public.t (d timestamp, CONSTRAINT d_ck CHECK (d > '2020-01-01'), v int, CONSTRAINT v_ck CHECK (v > 0));",
        "ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"v_ck\";|ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"d_ck\";|ALTER TABLE \"public\".\"t\" ALTER COLUMN \"d\" TYPE timestamp USING \"d\"::timestamp;|ALTER TABLE \"public\".\"t\" ALTER COLUMN \"v\" TYPE int USING \"v\"::int;|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"d_ck\"|CHECK (d > '2020-01-01') NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"d_ck\";|ALTER TABLE \"public\".\"t\"|ADD CONSTRAINT \"v_ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"v_ck\";",
        DisplayName = "a CHECK that does not fit the new type (RetypedColumnExpressionEndToEndTests)")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE INDEX t_new ON s.t (g);",
        "ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|CREATE INDEX \"t_new\" ON \"s\".\"t\" USING btree (\"g\");",
        DisplayName = "an index the publish adds on the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_fk FOREIGN KEY (g) REFERENCES s.o (id)); CREATE TABLE s.o (id int PRIMARY KEY);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_fk FOREIGN KEY (g) REFERENCES s.o (id)); CREATE TABLE s.o (id int PRIMARY KEY);",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_fk\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_fk\"",
        DisplayName = "a foreign key on the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_pk PRIMARY KEY (g));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_pk PRIMARY KEY (g));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_pk\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int NOT NULL GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_pk\"",
        DisplayName = "a primary key on the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_uq UNIQUE (id) INCLUDE (g));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_uq UNIQUE (id) INCLUDE (g));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_uq\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_uq\"",
        DisplayName = "a unique constraint that includes the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_ex EXCLUDE USING gist (int4range(g, n) WITH &&));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_ex EXCLUDE USING gist (int4range(g, n) WITH &&));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_ex\"",
        DisplayName = "an exclusion constraint on an expression of the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE INDEX t_inc ON s.t (id) INCLUDE (g);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE INDEX t_inc ON s.t (id) INCLUDE (g);",
        "DROP INDEX \"s\".\"t_inc\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|CREATE INDEX \"t_inc\" ON \"s\".\"t\" USING btree (\"id\") INCLUDE (\"g\");",
        DisplayName = "an index that includes the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE INDEX t_key ON s.t (g);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE INDEX t_key ON s.t (g);",
        "DROP INDEX \"s\".\"t_key\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|CREATE INDEX \"t_key\" ON \"s\".\"t\" USING btree (\"g\");",
        DisplayName = "an index on the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE SCHEMA a; CREATE STATISTICS a.st ON id, g FROM s.t;",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE SCHEMA a; CREATE STATISTICS a.st ON id, g FROM s.t;",
        "DROP STATISTICS \"a\".\"st\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|CREATE STATISTICS \"a\".\"st\" ON \"id\", \"g\" FROM \"s\".\"t\";",
        DisplayName = "statistics in another schema")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_ck CHECK (t.g > 0));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_ck CHECK (t.g > 0));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_ck\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_ck\"|CHECK (t.g > 0) NOT VALID;|ALTER TABLE \"s\".\"t\" VALIDATE CONSTRAINT \"t_ck\";",
        DisplayName = "a CHECK that names the column with its table")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql AS 'SELECT x'; ALTER TABLE s.t ADD CONSTRAINT t_fck CHECK (s.f(g) > 0);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql AS 'SELECT x'; ALTER TABLE s.t ADD CONSTRAINT t_fck CHECK (s.f(g) > 0);",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_fck\";|DROP FUNCTION \"s\".\"f\"(int);|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|CREATE OR REPLACE FUNCTION \"s\".\"f\"(x int)|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_fck\"|CHECK (s.f(g) > 0) NOT VALID;|ALTER TABLE \"s\".\"t\" VALIDATE CONSTRAINT \"t_fck\";",
        DisplayName = "a CHECK whose function is created again too")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE TABLE s.k (CONSTRAINT ck CHECK (g > 0)) INHERITS (s.t); CREATE TABLE s.gk (CONSTRAINT ck CHECK (g > 0)) INHERITS (s.k); ALTER TABLE s.t ADD CONSTRAINT ck CHECK (g > 0);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE TABLE s.k (CONSTRAINT ck CHECK (g > 0)) INHERITS (s.t); CREATE TABLE s.gk (CONSTRAINT ck CHECK (g > 0)) INHERITS (s.k); ALTER TABLE s.t ADD CONSTRAINT ck CHECK (g > 0);",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"k\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"gk\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"gk\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"gk\" VALIDATE CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"k\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"k\" VALIDATE CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"t\" VALIDATE CONSTRAINT \"ck\";",
        DisplayName = "a CHECK the child and the grandchild state too")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE TABLE s.u (g int, CONSTRAINT ck CHECK (g > 0)); ALTER TABLE s.t ADD CONSTRAINT ck CHECK (g > 0);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE TABLE s.u (g int, CONSTRAINT ck CHECK (g > 0)); ALTER TABLE s.t ADD CONSTRAINT ck CHECK (g > 0);",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"t\" VALIDATE CONSTRAINT \"ck\";",
        DisplayName = "a CHECK of the same name on a table whose column stays")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE DOMAIN s.d AS int CONSTRAINT d_ck CHECK (VALUE > 0);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE DOMAIN s.d AS int CONSTRAINT d_ck CHECK (VALUE > 0);",
        "ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;",
        DisplayName = "a domain's CHECK")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); GRANT SELECT (g) ON s.t TO rdr;",
        "ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;",
        DisplayName = "a grant the publish adds on the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, \"Gx\" int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT t_ex EXCLUDE USING gist (int4range(\"Gx\", n) WITH &&));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, \"Gx\" int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT t_ex EXCLUDE USING gist (int4range(\"Gx\", n) WITH &&));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"Gx\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"Gx\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_ex\"",
        DisplayName = "an exclusion constraint on a quoted column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT ck CHECK (g > 0)); CREATE TABLE s.u (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT ck CHECK (g > 0));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT ck CHECK (g > 0)); CREATE TABLE s.u (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED, CONSTRAINT ck CHECK (g > 0));",
        "ALTER TABLE \"s\".\"u\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"u\" DROP COLUMN \"g\";|ALTER TABLE \"s\".\"u\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 3) STORED;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"t\" VALIDATE CONSTRAINT \"ck\";|ALTER TABLE \"s\".\"u\"|ADD CONSTRAINT \"ck\"|CHECK (g > 0) NOT VALID;|ALTER TABLE \"s\".\"u\" VALIDATE CONSTRAINT \"ck\";",
        DisplayName = "a CHECK of the same name on two tables whose columns are made again")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, v int, CONSTRAINT t_ex EXCLUDE USING gist (int4range(v, id) WITH &&));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, v bigint, CONSTRAINT t_ex EXCLUDE USING gist (int4range(v, id) WITH &&));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_ex\";|ALTER TABLE \"s\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_ex\"",
        DisplayName = "retyped: an exclusion constraint on an expression")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, v int); CREATE INDEX t_mix ON s.t (id, (v + 1));",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, v bigint); CREATE INDEX t_mix ON s.t (id, (v + 1));",
        "DROP INDEX \"s\".\"t_mix\";|ALTER TABLE \"s\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|CREATE INDEX \"t_mix\" ON \"s\".\"t\" USING btree (\"id\", (v + 1));",
        DisplayName = "retyped: an index on a column and an expression")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, v int); CREATE STATISTICS s.st ON id, (v * 2) FROM s.t;",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, v bigint); CREATE STATISTICS s.st ON id, (v * 2) FROM s.t;",
        "DROP STATISTICS \"s\".\"st\";|ALTER TABLE \"s\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;|CREATE STATISTICS \"s\".\"st\" ON \"id\", (v * 2) FROM \"s\".\"t\";",
        DisplayName = "retyped: statistics on a column and an expression")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, v int); CREATE INDEX t_plain ON s.t (v); CREATE STATISTICS s.st2 ON id, v FROM s.t;",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, v bigint); CREATE INDEX t_plain ON s.t (v); CREATE STATISTICS s.st2 ON id, v FROM s.t;",
        "ALTER TABLE \"s\".\"t\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;",
        DisplayName = "retyped: an index and statistics on the column alone")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.k (z int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.k (z int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"k\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"s\".\"k\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"k\" VALIDATE CONSTRAINT \"c\";|ALTER TABLE \"s\".\"p\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"p\" VALIDATE CONSTRAINT \"c\";",
        DisplayName = "a parent's CHECK a child states too is dropped before the child's and added after it")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.zp (id int, x int GENERATED ALWAYS AS (id * 2) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.ak (z int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.zp);",
        "CREATE SCHEMA s; CREATE TABLE s.zp (id int, x int GENERATED ALWAYS AS (id * 3) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.ak (z int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.zp);",
        "ALTER TABLE \"s\".\"zp\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"ak\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"zp\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"zp\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"s\".\"ak\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"ak\" VALIDATE CONSTRAINT \"c\";|ALTER TABLE \"s\".\"zp\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"zp\" VALIDATE CONSTRAINT \"c\";",
        DisplayName = "the same whatever the tables are named")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.g (y int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED, CONSTRAINT c CHECK (x > 0)); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.g (y int, CONSTRAINT c CHECK (x > 0)) INHERITS (s.k);",
        "ALTER TABLE \"s\".\"p\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"g\" DROP CONSTRAINT \"c\";|ALTER TABLE \"s\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"s\".\"g\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"g\" VALIDATE CONSTRAINT \"c\";|ALTER TABLE \"s\".\"p\"|ADD CONSTRAINT \"c\"|CHECK (x > 0) NOT VALID;|ALTER TABLE \"s\".\"p\" VALIDATE CONSTRAINT \"c\";",
        DisplayName = "a grandchild's CHECK merged with its grandparent's")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (a int, b int, EXCLUDE USING btree ((a + 1) WITH =, b WITH =));",
        "CREATE SCHEMA s; CREATE TABLE s.t (a bigint, b int, EXCLUDE USING btree ((a + 1) WITH =, b WITH =));",
        "ALTER TABLE \"s\".\"t\" DROP CONSTRAINT \"t_expr_b_excl\";|ALTER TABLE \"s\".\"t\" ALTER COLUMN \"a\" TYPE bigint USING \"a\"::bigint;|ALTER TABLE \"s\".\"t\"|ADD CONSTRAINT \"t_expr_b_excl\"",
        DisplayName = "an exclusion constraint with an expression is rebuilt when a column it uses is retyped")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 2) STORED);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 3) STORED); GRANT SELECT (x) ON s.t TO PUBLIC;",
        "ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a grant the publish adds on a column made again is given once")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, qty int GENERATED ALWAYS AS (id * 2) STORED); CREATE STATISTICS s.st ON (qty + 1), id FROM s.t;",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, qty int GENERATED ALWAYS AS (id * 3) STORED); CREATE STATISTICS s.st ON (qty + 1), id FROM s.t;",
        "DROP STATISTICS \"s\".\"st\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"qty\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"qty\" int GENERATED ALWAYS AS (id * 3) STORED;|CREATE STATISTICS \"s\".\"st\" ON (qty + 1), \"id\" FROM \"s\".\"t\";",
        DisplayName = "a statistics object whose expression names the column is made again")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE INDEX t_x ON s.t (x);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE INDEX t_x ON s.t (x);",
        "DROP INDEX \"s\".\"t_x\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|CREATE INDEX \"t_x\" ON \"s\".\"t\" USING btree (\"x\");",
        DisplayName = "an index on the column is made again")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 2) STORED, w int); CREATE INDEX t_x ON s.t (w) INCLUDE (x);",
        "CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 3) STORED, w int); CREATE INDEX t_x ON s.t (w) INCLUDE (x);",
        "DROP INDEX \"s\".\"t_x\";|ALTER TABLE \"s\".\"t\" DROP COLUMN \"x\";|ALTER TABLE \"s\".\"t\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|CREATE INDEX \"t_x\" ON \"s\".\"t\" USING btree (\"w\") INCLUDE (\"x\");",
        DisplayName = "an index that includes the column is made again")]
    public void TheScriptRebuildsWhatUsesTheColumn(string before, string after, string expected)
        => CollectionAssert.AreEqual(expected.Split('|'), InheritedColumnScriptDeployTests.Lines(before, after));

    [TestMethod]
    public void ACheckRebuiltForAnEnumSwapKeepsThatReasonWhenItsColumnIsMadeAgainToo()
    {
        var (oldModel, newModel) = (
            Build("CREATE SCHEMA s; CREATE TYPE s.e AS ENUM ('a', 'b', 'c'); CREATE TABLE s.t (id int, v s.e, x int GENERATED ALWAYS AS (id * 2) STORED, CONSTRAINT ck CHECK (v <> 'a' AND x > 0));"),
            Build("CREATE SCHEMA s; CREATE TYPE s.e AS ENUM ('a', 'c'); CREATE TABLE s.t (id int, v s.e, x int GENERATED ALWAYS AS (id * 3) STORED, CONSTRAINT ck CHECK (v <> 'a' AND x > 0));"));

        var drop = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .OfType<DropOperation>()
            .Single(static operation => operation.NodeId == "s.t.ck");

        Assert.AreEqual("s.t.ck is dropped here and recreated below: it uses a column of the enum type s.e, which is rebuilt under it, and PostgreSQL cannot carry it through the change.", drop.Reason);
    }

    [TestMethod]
    public void AGrantThePublishAddsOnAColumnMadeAgainIsGivenOnce()
    {
        var (oldModel, newModel) = (Build("CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 2) STORED);"),
            Build("CREATE SCHEMA s; CREATE TABLE s.t (id int, x int GENERATED ALWAYS AS (id * 3) STORED); GRANT SELECT (x) ON s.t TO PUBLIC;"));

        var grants = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .Select(static operation => operation.GenerateSql())
            .Where(static sql => sql.StartsWith("GRANT ", StringComparison.Ordinal))
            .ToArray();

        CollectionAssert.AreEqual(new[] { "GRANT SELECT (\"x\") ON TABLE \"s\".\"t\" TO PUBLIC;" }, grants);
    }

    [TestMethod]
    public void TheReasonSaysWhetherTheColumnIsMadeAgainOrRetyped()
    {
        var madeAgain = Drops(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED); CREATE INDEX t_ix ON s.t (g);",
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int, g int GENERATED ALWAYS AS (n * 3) STORED); CREATE INDEX t_ix ON s.t (g);");
        var retyped = Drops(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, v int); CREATE INDEX t_ix ON s.t ((v + 1));",
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, v bigint); CREATE INDEX t_ix ON s.t ((v + 1));");

        Assert.AreEqual("s.t_ix is dropped here and recreated below: it uses column s.t.g, which is dropped and added again, and PostgreSQL drops it with the column.", madeAgain.Single().Reason);
        Assert.AreEqual("s.t_ix is dropped here and recreated below: it uses column s.t.v, whose type changes, and PostgreSQL would keep its expression with casts to the old type.", retyped.Single().Reason);
    }

    [TestMethod]
    public void APrivilegeTheProjectLeavesOutIsGivenAgainWithItsReason()
    {
        const string Before = "CREATE TABLE s.t (n int, g int GENERATED ALWAYS AS (n * 2) STORED);";
        var (oldModel, newModel) = (Build("CREATE SCHEMA s; " + Before), Build("CREATE SCHEMA s; " + Before.Replace("n * 2", "n * 3", StringComparison.Ordinal)));
        oldModel.UnmodeledPrivileges = [new UnmodeledPrivilege("table", "s", "t", "GRANT SELECT (g) ON TABLE s.t TO rdr") { Columns = ["g"], ColumnPrivilege = "SELECT", ColumnGrantTail = "ON TABLE s.t TO rdr" }];

        var restored = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations.OfType<PreservedStatementOperation>().Single();

        Assert.AreEqual("Column s.t.g was dropped and added again above; this privilege on it is restored (grants are not modeled).", restored.Reason);
    }

    private static DropOperation[] Drops(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations.OfType<DropOperation>().ToArray();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
