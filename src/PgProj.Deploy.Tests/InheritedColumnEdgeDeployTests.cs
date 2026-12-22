// G-459 (package P4)
namespace PgProj.Deploy.Tests;

/// <summary>
/// G-438, G-440 and G-441: the statements a change to an <c>INHERITS</c> parent or a partitioned table writes for its children, grandchildren and partitions, in
/// the cases <c>InheritedColumnScriptDeployTests</c> leaves out: renames the children repeat, columns added to the children that list them, drops that leave a
/// column to the child that keeps it, expressions changed below, and the NOT NULL constraints the tables below name otherwise.
/// </summary>
[TestClass]
public sealed class InheritedColumnEdgeDeployTests
{
    [TestMethod]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (v int); CREATE TABLE s.k (v int, z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (\n-- @renamed-from: v\nw int); CREATE TABLE s.k (w int, z int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" RENAME COLUMN \"v\" TO \"w\";",
        DisplayName = "a child that repeats a renamed column of its parent takes the rename")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int, u int); CREATE TABLE s.k (v int, u int, z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int,\n-- @renamed-from: v\nw int,\n-- @renamed-from: u\nx int); CREATE TABLE s.k (w int, x int, z int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" RENAME COLUMN \"v\" TO \"w\";\nALTER TABLE \"s\".\"p\" RENAME COLUMN \"u\" TO \"x\";",
        DisplayName = "two renamed columns of the parent are renamed once")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.g (y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, w int DEFAULT 1); CREATE TABLE s.k (w int DEFAULT 2, z int) INHERITS (s.p); CREATE TABLE s.g (w int DEFAULT 3, y int) INHERITS (s.k);",
        "ALTER TABLE \"s\".\"g\" ADD COLUMN \"w\" int DEFAULT 3;\nALTER TABLE \"s\".\"k\" ADD COLUMN \"w\" int DEFAULT 2;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int DEFAULT 1;\nALTER TABLE ONLY \"s\".\"g\" ALTER COLUMN \"w\" SET DEFAULT 3;",
        DisplayName = "a column is added to a grandchild before its parent and the table above")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.b (z int) INHERITS (s.p); CREATE TABLE s.a (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, w int); CREATE TABLE s.b (w int NOT NULL, z int) INHERITS (s.p); CREATE TABLE s.a (w int NOT NULL, z int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"a\" ADD COLUMN \"w\" int NOT NULL;\nALTER TABLE \"s\".\"b\" ADD COLUMN \"w\" int NOT NULL;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int;",
        DisplayName = "children that list an added column get it in name order")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, w int); CREATE TABLE s.k (id int, w int NOT NULL, z int);",
        "ALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"p\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"w\" int NOT NULL;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int;",
        DisplayName = "a child that leaves its parent adds the column itself")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.c (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, w int); CREATE TABLE s.k (w int NOT NULL, z int) INHERITS (s.p);",
        "DROP TABLE \"s\".\"c\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"w\" int NOT NULL;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int;",
        DisplayName = "a child dropped with the change has nothing added")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int); CREATE TABLE s.k (x int, z int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" ALTER COLUMN \"x\" DROP EXPRESSION;",
        DisplayName = "a parent's generated column becomes ordinary under a child that lists it")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.b (z int) INHERITS (s.p); CREATE TABLE s.a (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (v int, z int) INHERITS (s.p); CREATE TABLE s.b (z int) INHERITS (s.p); CREATE TABLE s.a (z int) INHERITS (s.p);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"a\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"b\" DROP COLUMN \"v\";",
        DisplayName = "children that only inherit a column lose it in name order after ONLY")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.a (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (v int, z int) INHERITS (s.p);",
        "DROP TABLE \"s\".\"a\";\nALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a dropped child is not dropped from when another takes the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (id int, z int);",
        "ALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"p\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"v\";\nALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that leaves its parent keeps its values")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (v int, z int) INHERITS (s.p); CREATE TABLE s.g (y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (v int, z int) INHERITS (s.p); CREATE TABLE s.g (y int) INHERITS (s.k);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that lists the column keeps it and the parent's drop is plain")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.s (u int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.s (v int, u int) INHERITS (s.p);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "another parent keeps the column for the child that inherits from both")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q, s.r);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"q\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"r\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"v\";",
        DisplayName = "two parents drop a column a child leaves the third parent of")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k1 (z int) INHERITS (s.p); CREATE TABLE s.g1 (y int) INHERITS (s.k1); CREATE TABLE s.k2 (z int) INHERITS (s.p); CREATE TABLE s.g2 (y int) INHERITS (s.k2);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k1 (z int) INHERITS (s.p); CREATE TABLE s.g1 (v int, y int) INHERITS (s.k1); CREATE TABLE s.k2 (z int) INHERITS (s.p); CREATE TABLE s.g2 (v int, y int) INHERITS (s.k2);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE ONLY \"s\".\"k1\" DROP COLUMN \"v\";\nALTER TABLE ONLY \"s\".\"k2\" DROP COLUMN \"v\";",
        DisplayName = "grandchildren that take the column keep it through ONLY on each level")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (id int, z int, w int);",
        "ALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"p\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"w\" int;\nALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that leaves and drops the column drops it itself")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p); CREATE TABLE s.h (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (s.k); CREATE TABLE s.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (s.p); CREATE TABLE s.h (x int GENERATED ALWAYS AS (id * 8) STORED, y int) INHERITS (s.k); CREATE TABLE s.g (x int GENERATED ALWAYS AS (id * 8) STORED, y int) INHERITS (s.k);",
        "EXECUTE 'ALTER TABLE ONLY \"s\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';\nEXECUTE 'ALTER TABLE ONLY \"s\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 8)';\nEXECUTE 'ALTER TABLE ONLY \"s\".\"h\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 8)';",
        DisplayName = "two grandchildren change their expressions in name order")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p); COMMENT ON COLUMN s.k.x IS 'mine';",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 3) STORED, z int) INHERITS (s.p); COMMENT ON COLUMN s.k.x IS 'mine';",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a child whose expression becomes its parent's new one")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int NOT NULL) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int CONSTRAINT p_n_not_null NOT NULL); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2);",
        "ALTER TABLE \"s\".\"p\" ALTER COLUMN \"n\" SET NOT NULL;\nALTER TABLE \"s\".\"c\" ALTER COLUMN \"n\" SET NOT NULL;\nALTER TABLE \"s\".\"o\" ALTER COLUMN \"n\" SET NOT NULL;",
        DisplayName = "a partition named otherwise gets its own name when the column becomes NOT NULL")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int CONSTRAINT p_x NOT NULL) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int CONSTRAINT p_y NOT NULL) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2);",
        "ALTER TABLE \"s\".\"p\" RENAME CONSTRAINT \"p_x\" TO \"p_y\";\n-- TODO: The NOT NULL constraint of column \"n\" of \"s\".\"c\" is named \"p_x\" in the database and \"p_y\" in the project. PostgreSQL cannot rename it: a table above has the constraint too, or one below has it under another name. State the database's name, or leave the name out.",
        DisplayName = "a renamed NOT NULL constraint that a partition has too is left with a TODO")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2); COMMENT ON TABLE s.p IS 'a';",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int NOT NULL, n int) PARTITION BY LIST (id); CREATE TABLE s.o (id int NOT NULL, n int CONSTRAINT o_x NOT NULL); ALTER TABLE s.p ATTACH PARTITION s.o FOR VALUES IN (1); CREATE TABLE s.c PARTITION OF s.p FOR VALUES IN (2);",
        "ALTER TABLE \"s\".\"o\" ALTER COLUMN \"n\" SET NOT NULL;\nEXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"s\".\"o\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"s\".\"o\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"s\".\"o\"'::regclass AND attname = 'n')]::int2[]), 'o_x');",
        DisplayName = "an attached partition names its NOT NULL constraint")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int); CREATE TABLE s.k (n int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE s.k (id int, n int CONSTRAINT k_x NOT NULL);",
        "ALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"q\";\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"n\" SET NOT NULL;\nEXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"s\".\"k\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"s\".\"k\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"s\".\"k\"'::regclass AND attname = 'n')]::int2[]), 'k_x');\nALTER TABLE \"s\".\"q\" ALTER COLUMN \"n\" SET NOT NULL;\nEXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"s\".\"q\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"s\".\"q\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"s\".\"q\"'::regclass AND attname = 'n')]::int2[]), 'q_x');",
        DisplayName = "a child that leaves its parent names its own constraint")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int); CREATE TABLE s.k (n int) INHERITS (s.q); CREATE TABLE s.j (m int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE s.k (n int CONSTRAINT k_x NOT NULL) INHERITS (s.q);",
        "DROP TABLE \"s\".\"j\";\nEXECUTE 'ALTER TABLE \"s\".\"k\" ADD CONSTRAINT \"k_x\" NOT NULL \"n\"';\nEXECUTE 'ALTER TABLE \"s\".\"q\" ADD CONSTRAINT \"q_x\" NOT NULL \"n\"';\nEXECUTE 'ALTER TABLE \"s\".\"q\" ALTER COLUMN \"n\" SET NOT NULL';\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"n\" SET NOT NULL;",
        DisplayName = "a child dropped with the change is not named")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL NO INHERIT); CREATE TABLE s.k (n int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE s.k (n int CONSTRAINT k_x NOT NULL) INHERITS (s.q);",
        "ALTER TABLE \"s\".\"q\" ALTER CONSTRAINT \"q_x\" INHERIT;\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"n\" SET NOT NULL;",
        DisplayName = "a NO INHERIT constraint that becomes inherited")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.j (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, w int); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.j (id int, z int);",
        "ALTER TABLE \"s\".\"j\" NO INHERIT \"s\".\"p\";\nALTER TABLE \"s\".\"p\" ADD COLUMN \"w\" int;",
        DisplayName = "a child that leaves its parent is not given the parent's added column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); COMMENT ON TABLE s.p IS 'c'; CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (s.p);",
        "EXECUTE 'ALTER TABLE ONLY \"s\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';",
        DisplayName = "a child's own expression changes under a parent that keeps its own")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int); CREATE TABLE s.k (n int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL NO INHERIT); CREATE TABLE s.k (n int CONSTRAINT k_x NOT NULL) INHERITS (s.q);",
        "ALTER TABLE \"s\".\"q\" ADD CONSTRAINT \"q_x\" NOT NULL \"n\" NO INHERIT;\nEXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"s\".\"q\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"s\".\"q\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"s\".\"q\"'::regclass AND attname = 'n')]::int2[]), 'q_x');\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"n\" SET NOT NULL;\nEXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"s\".\"k\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"s\".\"k\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"s\".\"k\"'::regclass AND attname = 'n')]::int2[]), 'k_x');",
        DisplayName = "a NO INHERIT constraint leaves the child to name its own")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE s.k (z int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_y NOT NULL); CREATE TABLE s.k (z int) INHERITS (s.q);",
        "ALTER TABLE \"s\".\"q\" RENAME CONSTRAINT \"q_x\" TO \"q_y\";",
        DisplayName = "a renamed NOT NULL constraint the child has too is renamed once")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.q (id int, n int); CREATE TABLE s.k (z int) INHERITS (s.q); CREATE TABLE s.j (z int) INHERITS (s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE s.k (id int, z int); CREATE TABLE s.j (n int CONSTRAINT j_x NOT NULL, z int) INHERITS (s.q);",
        "EXECUTE 'ALTER TABLE \"s\".\"j\" ADD CONSTRAINT \"j_x\" NOT NULL \"n\"';\nEXECUTE 'ALTER TABLE \"s\".\"q\" ADD CONSTRAINT \"q_x\" NOT NULL \"n\"';\nEXECUTE 'ALTER TABLE \"s\".\"q\" ALTER COLUMN \"n\" SET NOT NULL';\nALTER TABLE \"s\".\"j\" ALTER COLUMN \"n\" SET NOT NULL;\nALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"q\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"n\";",
        DisplayName = "a child that leaves is not named and one that stays names its own")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); COMMENT ON TABLE s.p IS 'c'; CREATE TABLE s.k (v int, z int) INHERITS (s.p);",
        "",
        DisplayName = "a child that comes to list a column its parent keeps needs nothing")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int,\n-- @renamed-from: x\ny int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE s.k (y int GENERATED ALWAYS AS (id * 6) STORED, z int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" RENAME COLUMN \"x\" TO \"y\";\nALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"y\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"y\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"y\" int GENERATED ALWAYS AS (id * 6) STORED;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"y\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a renamed generated column the child repeats is dropped under its new name")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (w int, z int) INHERITS (s.p, s.q, s.r); CREATE TABLE s.g (v int, y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.g (v int, w int, y int) INHERITS (s.k);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"q\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"r\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"v\";\nALTER TABLE ONLY \"s\".\"k\" DROP COLUMN \"w\";",
        DisplayName = "a child that leaves the last parent with the column drops it, above a grandchild that lists it")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that keeps the column from another parent")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.m (v int, u int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.m (u int) INHERITS (s.p);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"m\" DROP COLUMN \"v\";",
        DisplayName = "a child that lists the column drops it with its own alter")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (z int) INHERITS (s.p); CREATE TABLE s.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (z int) INHERITS (s.p); COMMENT ON TABLE s.k IS 'c'; CREATE TABLE s.g (x int GENERATED ALWAYS AS (id * 8) STORED, y int) INHERITS (s.k);",
        "EXECUTE 'ALTER TABLE ONLY \"s\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 8)';",
        DisplayName = "a grandchild's own expression changes under a child that inherits the column")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int); CREATE TABLE s.k (id int, x int, z int);",
        "ALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"p\";\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"x\" DROP EXPRESSION;\nALTER TABLE \"s\".\"p\" ALTER COLUMN \"x\" DROP EXPRESSION;",
        DisplayName = "a child that leaves its parent keeps the values of a column made ordinary")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q, s.r); CREATE TABLE s.g (y int) INHERITS (s.k);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int); CREATE TABLE s.r (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.g (v int, y int) INHERITS (s.k);",
        "ALTER TABLE \"s\".\"p\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"q\" DROP COLUMN \"v\";\nALTER TABLE \"s\".\"k\" NO INHERIT \"s\".\"r\";\nALTER TABLE ONLY \"s\".\"k\" DROP COLUMN \"v\";",
        DisplayName = "a child that leaves the last parent with the column keeps it for a grandchild that takes it")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k1 (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p); CREATE TABLE s.k2 (x int GENERATED ALWAYS AS (id * 6) STORED, z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE s.k1 (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (s.p); CREATE TABLE s.k2 (x int GENERATED ALWAYS AS (id * 8) STORED, z int) INHERITS (s.p);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k1\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k2\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k1\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 7) STORED;\nALTER TABLE \"s\".\"k2\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 8) STORED;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "two children with their own expressions are made again with the parent's")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.k1 (v int, z int) INHERITS (s.p); CREATE TABLE s.k2 (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.k1 (v int, z int) INHERITS (s.p); CREATE TABLE s.k2 (v int, z int) INHERITS (s.p);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that lists the column keeps it while another takes it")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, v int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.m (z int) INHERITS (s.p);",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int); CREATE TABLE s.q (id int, v int); CREATE TABLE s.k (z int) INHERITS (s.p, s.q); CREATE TABLE s.m (v int, z int) INHERITS (s.p);",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "a child that keeps the column through another parent is left alone")]
    [DataRow("CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE s.k (x int NOT NULL GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (s.p); ALTER TABLE s.k ALTER COLUMN x SET STATISTICS 50;",
        "CREATE SCHEMA s; CREATE TABLE s.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE s.k (x int NOT NULL GENERATED ALWAYS AS (id * 3) STORED, z int) INHERITS (s.p); ALTER TABLE s.k ALTER COLUMN x SET STATISTICS 50;",
        "ALTER TABLE ONLY \"s\".\"p\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k\" DROP COLUMN \"x\";\nALTER TABLE \"s\".\"k\" ADD COLUMN \"x\" int NOT NULL GENERATED ALWAYS AS (id * 3) STORED;\nALTER TABLE \"s\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;\nALTER TABLE \"s\".\"k\" ALTER COLUMN \"x\" SET NOT NULL;",
        DisplayName = "a child's NOT NULL generated column ends up as its parent's")]
    public void TheScriptIsAsTheCaseNeeds(string before, string after, string expected)
        => CollectionAssert.AreEqual(expected.Length == 0 ? Array.Empty<string>() : expected.Split('\n'), InheritedColumnScriptDeployTests.Lines(before, after));
}
