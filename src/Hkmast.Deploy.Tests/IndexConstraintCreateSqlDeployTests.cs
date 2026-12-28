// G-459 (package P1)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.CreateSqlSupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE INDEX</c> and <c>ADD CONSTRAINT</c> <c>publish</c> writes, found by mutation testing: an index's cluster and replica identity statements, one with
/// no key refused, the block that gives a rival's partitions their indexes, the block that renames a new partition's clone, a key constraint's deferral and included
/// columns, an exclusion constraint's elements, a foreign key's actions, the constraints refused when the model lacks what their statement needs, and the parentheses
/// of a clause's expression around a string or name that holds one.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class IndexConstraintCreateSqlDeployTests
{
    private const string RivalTables = """
        CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
        CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);

        """;

    private const string Rivals = """
        CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
        CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
        CREATE INDEX r1_asc_desc ON public.r1 (created_at, id DESC);
        CREATE INDEX r1_desc_desc ON public.r1 (created_at DESC, id DESC);
        ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r1_asc_desc;
        ALTER INDEX public.r_desc_desc ATTACH PARTITION public.r1_desc_desc;
        """;

    [TestMethod]
    public void AnIndexTheTableIsClusteredOnOrReplicatesByIsFollowedByThatStatement()
    {
        const string sql = """
            CREATE TABLE public.t (a int, b int NOT NULL);
            CREATE INDEX i ON public.t (a);
            ALTER TABLE public.t CLUSTER ON i;
            CREATE UNIQUE INDEX u ON public.t (b);
            ALTER TABLE public.t REPLICA IDENTITY USING INDEX u;
            """;

        Assert.AreEqual("CREATE INDEX \"i\" ON \"public\".\"t\" USING btree (\"a\");\nALTER TABLE \"public\".\"t\" CLUSTER ON \"i\";", CreateSql(sql, "public.i"));
        Assert.AreEqual("CREATE UNIQUE INDEX \"u\" ON \"public\".\"t\" USING btree (\"b\");\nALTER TABLE \"public\".\"t\" REPLICA IDENTITY USING INDEX \"u\";", CreateSql(sql, "public.u"));
    }

    [TestMethod]
    public void AnIndexWithNoKeyIsRefusedAndItsPlaceholderNamesItsTable()
    {
        var model = Build("CREATE TABLE public.t (a int);\nCREATE INDEX i ON public.t (a);\nCREATE UNIQUE INDEX u ON public.t (a);");
        var plain = model.Indexes["public.i"] with { KeyElements = [], KeyColumns = [] };
        var unique = model.Indexes["public.u"] with { KeyElements = [], KeyColumns = [] };

        Assert.IsTrue(IsRefused(plain, ChangeNodeKind.Index));
        Assert.AreEqual("CREATE INDEX \"i\" ON \"public\".\"t\" (\n    -- TODO: Add index expression\n);", Generate(plain, ChangeNodeKind.Index));
        Assert.AreEqual("CREATE UNIQUE INDEX \"u\" ON \"public\".\"t\" (\n    -- TODO: Add index expression\n);", Generate(unique, ChangeNodeKind.Index));
    }

    [TestMethod]
    public void ARivalsPartitionsWithoutADeclaredIndexGetOneEachInOneBlockSubPartitionsFirst()
    {
        const string sql = RivalTables + """
            CREATE TABLE public.r2 PARTITION OF public.r FOR VALUES IN (2) PARTITION BY LIST (created_at);
            CREATE TABLE public.r2_1 PARTITION OF public.r2 FOR VALUES IN (1);
            CREATE TABLE public.r3 PARTITION OF public.r FOR VALUES IN (3);

            """ + Rivals;

        Assert.AreEqual(
            """
            CREATE INDEX "r_asc_desc" ON ONLY "public"."r" USING btree ("created_at", "id" DESC);
            DO $hkmast$
            DECLARE
                known oid[];
                made1 regclass;
                made2 regclass;
                made3 regclass;
            BEGIN
                known := ARRAY(SELECT indexrelid FROM pg_catalog.pg_index WHERE indrelid = '"public"."r2"'::regclass);
                EXECUTE 'CREATE INDEX ON ONLY "public"."r2" USING btree ("created_at", "id" DESC)';
                SELECT indexrelid::regclass INTO STRICT made1 FROM pg_catalog.pg_index WHERE indrelid = '"public"."r2"'::regclass AND indexrelid <> ALL (known);
                known := ARRAY(SELECT indexrelid FROM pg_catalog.pg_index WHERE indrelid = '"public"."r2_1"'::regclass);
                EXECUTE 'CREATE INDEX ON "public"."r2_1" USING btree ("created_at", "id" DESC)';
                SELECT indexrelid::regclass INTO STRICT made2 FROM pg_catalog.pg_index WHERE indrelid = '"public"."r2_1"'::regclass AND indexrelid <> ALL (known);
                EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', made1, made2);
                EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', '"public"."r_asc_desc"'::regclass, made1);
                known := ARRAY(SELECT indexrelid FROM pg_catalog.pg_index WHERE indrelid = '"public"."r3"'::regclass);
                EXECUTE 'CREATE INDEX ON "public"."r3" USING btree ("created_at", "id" DESC)';
                SELECT indexrelid::regclass INTO STRICT made3 FROM pg_catalog.pg_index WHERE indrelid = '"public"."r3"'::regclass AND indexrelid <> ALL (known);
                EXECUTE format('ALTER INDEX %s ATTACH PARTITION %s', '"public"."r_asc_desc"'::regclass, made3);
            END
            $hkmast$;
            """.ReplaceLineEndings("\n"),
            CreateSql(sql, "public.r_asc_desc"));
    }

    [TestMethod]
    public void ARivalWhosePartitionsAllHaveADeclaredIndexIsCreatedOnOnlyWithNoBlock()
    {
        Assert.AreEqual(
            "CREATE INDEX \"r_asc_desc\" ON ONLY \"public\".\"r\" USING btree (\"created_at\", \"id\" DESC);",
            CreateSql(RivalTables + Rivals, "public.r_asc_desc"));
    }

    [TestMethod]
    public void ANewPartitionsCloneIsRenamedThenGivenItsStorageCommentAndCluster()
    {
        const string parent = "CREATE TABLE public.p (a int, b int) PARTITION BY LIST (a);\nCREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);\nCREATE INDEX p_a_idx ON public.p USING btree (a);\n";
        const string project = parent + """
            CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE INDEX p3_custom ON public.p3 USING btree (a) WITH (fillfactor = 70);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p3_custom;
            COMMENT ON INDEX public.p3_custom IS 'c';
            ALTER TABLE public.p3 CLUSTER ON p3_custom;
            """;

        Assert.AreEqual(
            """
            DO $hkmast$
            DECLARE
                clone regclass := (SELECT inh.inhrelid::regclass FROM pg_catalog.pg_inherits inh JOIN pg_catalog.pg_index ind ON ind.indexrelid = inh.inhrelid WHERE inh.inhparent = '"public"."p_a_idx"'::regclass AND ind.indrelid = '"public"."p3"'::regclass);
            BEGIN
                IF clone IS NULL THEN
                    RAISE EXCEPTION 'hkmast: PostgreSQL made no index of % for %', '"public"."p3"', '"public"."p_a_idx"';
                END IF;
                IF (SELECT relname FROM pg_catalog.pg_class WHERE oid = clone) <> 'p3_custom' THEN
                    EXECUTE format('ALTER INDEX %s RENAME TO %I', clone, 'p3_custom');
                END IF;
            END
            $hkmast$;
            ALTER INDEX "public"."p3_custom" SET (fillfactor = 70);
            COMMENT ON INDEX "public"."p3_custom" IS 'c';
            ALTER TABLE "public"."p3" CLUSTER ON "p3_custom";
            """.ReplaceLineEndings("\n"),
            OperationSql(Publish(Build(parent), Build(project)), "public.p3_custom"));
    }

    [TestMethod]
    public void AKeyConstraintsDeferralAndIncludedColumnsAreWritten()
    {
        const string sql = """
            CREATE TABLE public.t (a int, b int, c int);
            ALTER TABLE public.t ADD CONSTRAINT u UNIQUE (a) DEFERRABLE INITIALLY IMMEDIATE;
            ALTER TABLE public.t ADD CONSTRAINT u2 UNIQUE (b) INCLUDE (a, c) DEFERRABLE INITIALLY DEFERRED;
            """;

        Assert.AreEqual("ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"u\"\nUNIQUE (\"a\") DEFERRABLE INITIALLY IMMEDIATE;", CreateSql(sql, "public.t.u"));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"u2\"\nUNIQUE (\"b\") INCLUDE (\"a\", \"c\") DEFERRABLE INITIALLY DEFERRED;", CreateSql(sql, "public.t.u2"));
    }

    [TestMethod]
    public void AnExclusionConstraintIsWrittenWithItsElementsAndOnlyTheMethodAndPredicateItStates()
    {
        const string sql = """
            CREATE TABLE public.t (a int, b int);
            ALTER TABLE public.t ADD CONSTRAINT ex EXCLUDE (a WITH =, b WITH <>);
            ALTER TABLE public.t ADD CONSTRAINT ex2 EXCLUDE USING gist (a WITH =) WHERE (a > 0);
            """;
        var exclusion = Build(sql).Constraints["public.t.ex"];

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"ex\"\nEXCLUDE (\"a\" WITH =, \"b\" WITH <>);",
            Generate(exclusion with { ExclusionAccessMethod = null }, ChangeNodeKind.Constraint));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"ex2\"\nEXCLUDE USING gist (\"a\" WITH =) WHERE (a > 0);", CreateSql(sql, "public.t.ex2"));
    }

    [TestMethod]
    public void AConstraintWithoutWhatItsStatementNeedsIsRefused()
    {
        var model = Build("""
            CREATE TABLE public.r (a int PRIMARY KEY);
            CREATE TABLE public.t (a int, b int);
            ALTER TABLE public.t ADD CONSTRAINT ck CHECK (a > 0);
            ALTER TABLE public.t ADD CONSTRAINT ex EXCLUDE USING gist (a WITH =);
            ALTER TABLE public.t ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES public.r (a);
            CREATE UNIQUE INDEX ui ON public.t (b);
            ALTER TABLE public.t ADD CONSTRAINT uu UNIQUE USING INDEX ui;
            """);

        Assert.IsTrue(IsRefused(model.Constraints["public.t.ck"] with { RawCheckExpression = " " }, ChangeNodeKind.Constraint));
        Assert.IsTrue(IsRefused(model.Constraints["public.t.ex"] with { ExclusionElements = [] }, ChangeNodeKind.Constraint));
        Assert.IsTrue(IsRefused(model.Constraints["public.t.fk"] with { ForeignKeyColumns = [] }, ChangeNodeKind.Constraint));
        Assert.IsTrue(IsRefused(model.Constraints["public.t.uu"], ChangeNodeKind.Constraint));
        Assert.IsFalse(IsRefused(model.Constraints["public.t.ck"], ChangeNodeKind.Constraint));
        Assert.IsFalse(IsRefused(model.Constraints["public.t.ex"], ChangeNodeKind.Constraint));
        Assert.IsFalse(IsRefused(model.Constraints["public.t.fk"], ChangeNodeKind.Constraint));
    }

    [TestMethod]
    public void AForeignKeysActionsAreWrittenAndASetActionsColumnsOnlyWhenItNamesSome()
    {
        const string sql = """
            CREATE TABLE public.r (a int PRIMARY KEY, b int, UNIQUE (b, a));
            CREATE TABLE public.t (a int, b int, c int);
            ALTER TABLE public.t ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES public.r (a) ON UPDATE RESTRICT ON DELETE SET NULL;
            ALTER TABLE public.t ADD CONSTRAINT fk2 FOREIGN KEY (b, a) REFERENCES public.r (b, a) ON DELETE SET DEFAULT (a);
            ALTER TABLE public.t ADD CONSTRAINT fk3 FOREIGN KEY (c) REFERENCES public.r (a) MATCH FULL ON DELETE CASCADE;
            """;

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"fk\"\nFOREIGN KEY (\"a\") REFERENCES \"public\".\"r\" (\"a\") ON UPDATE RESTRICT ON DELETE SET NULL;",
            CreateSql(sql, "public.t.fk"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"fk2\"\nFOREIGN KEY (\"b\", \"a\") REFERENCES \"public\".\"r\" (\"b\", \"a\") ON DELETE SET DEFAULT (\"a\");",
            CreateSql(sql, "public.t.fk2"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"fk3\"\nFOREIGN KEY (\"c\") REFERENCES \"public\".\"r\" (\"a\") MATCH FULL ON DELETE CASCADE;",
            CreateSql(sql, "public.t.fk3"));
    }

    [TestMethod]
    [DataRow("CHECK ((a = ')'::text::int))", "CHECK (a = ')'::text::int)", DisplayName = "a parenthesis in a string")]
    [DataRow("CHECK ((a::text <> 'x'')y'))", "CHECK (a::text <> 'x'')y')", DisplayName = "a parenthesis after a doubled quote")]
    [DataRow("CHECK ((a::text <> 'it''s'))", "CHECK (a::text <> 'it''s')", DisplayName = "a doubled quote")]
    [DataRow("CHECK ((a::text <> ''))", "CHECK (a::text <> '')", DisplayName = "an empty string")]
    [DataRow("CHECK ((\"a)b\" > 0))", "CHECK (\"a)b\" > 0)", DisplayName = "a parenthesis in a quoted name")]
    [DataRow("CHECK (((a > 0)) AND (b > 0))", "CHECK (((a > 0)) AND (b > 0))", DisplayName = "two groups")]
    [DataRow("CHECK ((a::text = E'\\'') AND (b > 0))", "CHECK ((a::text = E'\\'') AND (b > 0))", DisplayName = "two groups, the first with an escaped quote")]
    public void AClausesOwnParenthesesAreFoundPastAStringOrQuotedNameThatHoldsOne(string written, string expected)
    {
        var sql = $"CREATE TABLE public.t (a int, b int, \"a)b\" int);\nALTER TABLE public.t ADD CONSTRAINT ck {written};";

        Assert.AreEqual($"ALTER TABLE \"public\".\"t\"\nADD CONSTRAINT \"ck\"\n{expected};", CreateSql(sql, "public.t.ck"));
    }

    [TestMethod]
    public void AClauseWhoseEscapedQuotesHideItsParenthesesIsWrittenWithItsExpression()
    {
        const string sql = "CREATE TABLE public.t (a text, b text);\nALTER TABLE public.t ADD CONSTRAINT ck CHECK ((a = E'\\'(' || E'x\\'y' || b));";

        Assert.Contains("a = E'\\'(' || E'x\\'y' || b)", CreateSql(sql, "public.t.ck"));
    }
}
