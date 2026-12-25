namespace Hkmast.Semantics;

/// <summary>
/// The operators PostgreSQL itself provides in <c>pg_catalog</c>, by name and operand types (G-407), so that a use whose operand types are known, and that
/// one of them takes exactly, is known to be the built-in operator: PostgreSQL takes an operator that accepts exactly the operands' types before it
/// considers any other (one reached through an implicit cast, or through a domain over the operands' types). Only for matching an operator use to the
/// project's operators: a built-in operator is never a project object.
/// </summary>
internal static class BuiltInOperators
{
    // Generated from PostgreSQL 14 and 18, the entries both have (the versions between have them too):
    //   SELECT oprname, oprleft, oprright FROM pg_operator WHERE oprnamespace = 'pg_catalog'::regnamespace
    // each type by its pg_type name (an array as its element's name and [], a missing operand as none). A missing entry only keeps a dependency edge, so
    // regenerating for a newer major version only lets more uses be told apart; entries are only ever added.
    private static readonly string[] Entries =
    [
        "!! none tsquery", "!~ bpchar text", "!~ name text", "!~ text text", "!~* bpchar text", "!~* name text",
        "!~* text text", "!~~ bpchar text", "!~~ bytea bytea", "!~~ name text", "!~~ text text", "!~~* bpchar text",
        "!~~* name text", "!~~* text text", "# bit bit", "# box box", "# int2 int2", "# int4 int4",
        "# int8 int8", "# line line", "# lseg lseg", "# none path", "# none polygon", "## line lseg",
        "## lseg box", "## lseg lseg", "## point box", "## point line", "## point lseg", "#- jsonb text[]",
        "#> json text[]", "#> jsonb text[]", "#>> json text[]", "#>> jsonb text[]", "% int2 int2", "% int4 int4",
        "% int8 int8", "% numeric numeric", "& bit bit", "& inet inet", "& int2 int2", "& int4 int4",
        "& int8 int8", "& macaddr macaddr", "& macaddr8 macaddr8", "&& anyarray anyarray", "&& anymultirange anymultirange", "&& anymultirange anyrange",
        "&& anyrange anymultirange", "&& anyrange anyrange", "&& box box", "&& circle circle", "&& inet inet", "&& polygon polygon",
        "&& tsquery tsquery", "&< anymultirange anymultirange", "&< anymultirange anyrange", "&< anyrange anymultirange", "&< anyrange anyrange", "&< box box",
        "&< circle circle", "&< polygon polygon", "&<| box box", "&<| circle circle", "&<| polygon polygon", "&> anymultirange anymultirange",
        "&> anymultirange anyrange", "&> anyrange anymultirange", "&> anyrange anyrange", "&> box box", "&> circle circle", "&> polygon polygon",
        "* anymultirange anymultirange", "* anyrange anyrange", "* box point", "* circle point", "* float4 float4", "* float4 float8",
        "* float4 money", "* float8 float4", "* float8 float8", "* float8 interval", "* float8 money", "* int2 int2",
        "* int2 int4", "* int2 int8", "* int2 money", "* int4 int2", "* int4 int4", "* int4 int8",
        "* int4 money", "* int8 int2", "* int8 int4", "* int8 int8", "* int8 money", "* interval float8",
        "* money float4", "* money float8", "* money int2", "* money int4", "* money int8", "* numeric numeric",
        "* path point", "* point point", "*< record record", "*<= record record", "*<> record record", "*= record record",
        "*> record record", "*>= record record", "+ aclitem[] aclitem", "+ anymultirange anymultirange", "+ anyrange anyrange", "+ box point",
        "+ circle point", "+ date int4", "+ date interval", "+ date time", "+ date timetz", "+ float4 float4",
        "+ float4 float8", "+ float8 float4", "+ float8 float8", "+ inet int8", "+ int2 int2", "+ int2 int4",
        "+ int2 int8", "+ int4 date", "+ int4 int2", "+ int4 int4", "+ int4 int8", "+ int8 inet",
        "+ int8 int2", "+ int8 int4", "+ int8 int8", "+ interval date", "+ interval interval", "+ interval time",
        "+ interval timestamp", "+ interval timestamptz", "+ interval timetz", "+ money money", "+ none float4", "+ none float8",
        "+ none int2", "+ none int4", "+ none int8", "+ none numeric", "+ numeric numeric", "+ numeric pg_lsn",
        "+ path path", "+ path point", "+ pg_lsn numeric", "+ point point", "+ time date", "+ time interval",
        "+ timestamp interval", "+ timestamptz interval", "+ timetz date", "+ timetz interval", "- aclitem[] aclitem", "- anymultirange anymultirange",
        "- anyrange anyrange", "- box point", "- circle point", "- date date", "- date int4", "- date interval",
        "- float4 float4", "- float4 float8", "- float8 float4", "- float8 float8", "- inet inet", "- inet int8",
        "- int2 int2", "- int2 int4", "- int2 int8", "- int4 int2", "- int4 int4", "- int4 int8",
        "- int8 int2", "- int8 int4", "- int8 int8", "- interval interval", "- jsonb int4", "- jsonb text",
        "- jsonb text[]", "- money money", "- none float4", "- none float8", "- none int2", "- none int4",
        "- none int8", "- none interval", "- none numeric", "- numeric numeric", "- path point", "- pg_lsn numeric",
        "- pg_lsn pg_lsn", "- point point", "- time interval", "- time time", "- timestamp interval", "- timestamp timestamp",
        "- timestamptz interval", "- timestamptz timestamptz", "- timetz interval", "-> json int4", "-> json text", "-> jsonb int4",
        "-> jsonb text", "->> json int4", "->> json text", "->> jsonb int4", "->> jsonb text", "-|- anymultirange anymultirange",
        "-|- anymultirange anyrange", "-|- anyrange anymultirange", "-|- anyrange anyrange", "/ box point", "/ circle point", "/ float4 float4",
        "/ float4 float8", "/ float8 float4", "/ float8 float8", "/ int2 int2", "/ int2 int4", "/ int2 int8",
        "/ int4 int2", "/ int4 int4", "/ int4 int8", "/ int8 int2", "/ int8 int4", "/ int8 int8",
        "/ interval float8", "/ money float4", "/ money float8", "/ money int2", "/ money int4", "/ money int8",
        "/ money money", "/ numeric numeric", "/ path point", "/ point point", "< anyarray anyarray", "< anyenum anyenum",
        "< anymultirange anymultirange", "< anyrange anyrange", "< bit bit", "< bool bool", "< box box", "< bpchar bpchar",
        "< bytea bytea", "< char char", "< circle circle", "< date date", "< date timestamp", "< date timestamptz",
        "< float4 float4", "< float4 float8", "< float8 float4", "< float8 float8", "< inet inet", "< int2 int2",
        "< int2 int4", "< int2 int8", "< int4 int2", "< int4 int4", "< int4 int8", "< int8 int2",
        "< int8 int4", "< int8 int8", "< interval interval", "< jsonb jsonb", "< lseg lseg", "< macaddr macaddr",
        "< macaddr8 macaddr8", "< money money", "< name name", "< name text", "< numeric numeric", "< oid oid",
        "< oid[] oid[]", "< path path", "< pg_lsn pg_lsn", "< record record", "< text name", "< text text",
        "< tid tid", "< time time", "< timestamp date", "< timestamp timestamp", "< timestamp timestamptz", "< timestamptz date",
        "< timestamptz timestamp", "< timestamptz timestamptz", "< timetz timetz", "< tsquery tsquery", "< tsvector tsvector", "< uuid uuid",
        "< varbit varbit", "< xid8 xid8", "<-> box box", "<-> box lseg", "<-> box point", "<-> circle circle",
        "<-> circle point", "<-> circle polygon", "<-> line line", "<-> line lseg", "<-> line point", "<-> lseg box",
        "<-> lseg line", "<-> lseg lseg", "<-> lseg point", "<-> path path", "<-> path point", "<-> point box",
        "<-> point circle", "<-> point line", "<-> point lseg", "<-> point path", "<-> point point", "<-> point polygon",
        "<-> polygon circle", "<-> polygon point", "<-> polygon polygon", "<-> tsquery tsquery", "<< anymultirange anymultirange", "<< anymultirange anyrange",
        "<< anyrange anymultirange", "<< anyrange anyrange", "<< bit int4", "<< box box", "<< circle circle", "<< inet inet",
        "<< int2 int4", "<< int4 int4", "<< int8 int4", "<< point point", "<< polygon polygon", "<<= inet inet",
        "<<| box box", "<<| circle circle", "<<| point point", "<<| polygon polygon", "<= anyarray anyarray", "<= anyenum anyenum",
        "<= anymultirange anymultirange", "<= anyrange anyrange", "<= bit bit", "<= bool bool", "<= box box", "<= bpchar bpchar",
        "<= bytea bytea", "<= char char", "<= circle circle", "<= date date", "<= date timestamp", "<= date timestamptz",
        "<= float4 float4", "<= float4 float8", "<= float8 float4", "<= float8 float8", "<= inet inet", "<= int2 int2",
        "<= int2 int4", "<= int2 int8", "<= int4 int2", "<= int4 int4", "<= int4 int8", "<= int8 int2",
        "<= int8 int4", "<= int8 int8", "<= interval interval", "<= jsonb jsonb", "<= lseg lseg", "<= macaddr macaddr",
        "<= macaddr8 macaddr8", "<= money money", "<= name name", "<= name text", "<= numeric numeric", "<= oid oid",
        "<= oid[] oid[]", "<= path path", "<= pg_lsn pg_lsn", "<= record record", "<= text name", "<= text text",
        "<= tid tid", "<= time time", "<= timestamp date", "<= timestamp timestamp", "<= timestamp timestamptz", "<= timestamptz date",
        "<= timestamptz timestamp", "<= timestamptz timestamptz", "<= timetz timetz", "<= tsquery tsquery", "<= tsvector tsvector", "<= uuid uuid",
        "<= varbit varbit", "<= xid8 xid8", "<> anyarray anyarray", "<> anyenum anyenum", "<> anymultirange anymultirange", "<> anyrange anyrange",
        "<> bit bit", "<> bool bool", "<> bpchar bpchar", "<> bytea bytea", "<> char char", "<> circle circle",
        "<> date date", "<> date timestamp", "<> date timestamptz", "<> float4 float4", "<> float4 float8", "<> float8 float4",
        "<> float8 float8", "<> inet inet", "<> int2 int2", "<> int2 int4", "<> int2 int8", "<> int4 int2",
        "<> int4 int4", "<> int4 int8", "<> int8 int2", "<> int8 int4", "<> int8 int8", "<> interval interval",
        "<> jsonb jsonb", "<> lseg lseg", "<> macaddr macaddr", "<> macaddr8 macaddr8", "<> money money", "<> name name",
        "<> name text", "<> numeric numeric", "<> oid oid", "<> oid[] oid[]", "<> pg_lsn pg_lsn", "<> point point",
        "<> record record", "<> text name", "<> text text", "<> tid tid", "<> time time", "<> timestamp date",
        "<> timestamp timestamp", "<> timestamp timestamptz", "<> timestamptz date", "<> timestamptz timestamp", "<> timestamptz timestamptz", "<> timetz timetz",
        "<> tsquery tsquery", "<> tsvector tsvector", "<> uuid uuid", "<> varbit varbit", "<> xid int4", "<> xid xid",
        "<> xid8 xid8", "<@ anyarray anyarray", "<@ anyelement anymultirange", "<@ anyelement anyrange", "<@ anymultirange anymultirange", "<@ anymultirange anyrange",
        "<@ anyrange anymultirange", "<@ anyrange anyrange", "<@ box box", "<@ circle circle", "<@ jsonb jsonb", "<@ lseg box",
        "<@ lseg line", "<@ point box", "<@ point circle", "<@ point line", "<@ point lseg", "<@ point path",
        "<@ point polygon", "<@ polygon polygon", "<@ tsquery tsquery", "<^ box box", "<^ point point", "= aclitem aclitem",
        "= anyarray anyarray", "= anyenum anyenum", "= anymultirange anymultirange", "= anyrange anyrange", "= bit bit", "= bool bool",
        "= box box", "= bpchar bpchar", "= bytea bytea", "= char char", "= cid cid", "= circle circle",
        "= date date", "= date timestamp", "= date timestamptz", "= float4 float4", "= float4 float8", "= float8 float4",
        "= float8 float8", "= inet inet", "= int2 int2", "= int2 int4", "= int2 int8", "= int4 int2",
        "= int4 int4", "= int4 int8", "= int8 int2", "= int8 int4", "= int8 int8", "= interval interval",
        "= jsonb jsonb", "= line line", "= lseg lseg", "= macaddr macaddr", "= macaddr8 macaddr8", "= money money",
        "= name name", "= name text", "= numeric numeric", "= oid oid", "= oid[] oid[]", "= path path",
        "= pg_lsn pg_lsn", "= record record", "= text name", "= text text", "= tid tid", "= time time",
        "= timestamp date", "= timestamp timestamp", "= timestamp timestamptz", "= timestamptz date", "= timestamptz timestamp", "= timestamptz timestamptz",
        "= timetz timetz", "= tsquery tsquery", "= tsvector tsvector", "= uuid uuid", "= varbit varbit", "= xid int4",
        "= xid xid", "= xid8 xid8", "> anyarray anyarray", "> anyenum anyenum", "> anymultirange anymultirange", "> anyrange anyrange",
        "> bit bit", "> bool bool", "> box box", "> bpchar bpchar", "> bytea bytea", "> char char",
        "> circle circle", "> date date", "> date timestamp", "> date timestamptz", "> float4 float4", "> float4 float8",
        "> float8 float4", "> float8 float8", "> inet inet", "> int2 int2", "> int2 int4", "> int2 int8",
        "> int4 int2", "> int4 int4", "> int4 int8", "> int8 int2", "> int8 int4", "> int8 int8",
        "> interval interval", "> jsonb jsonb", "> lseg lseg", "> macaddr macaddr", "> macaddr8 macaddr8", "> money money",
        "> name name", "> name text", "> numeric numeric", "> oid oid", "> oid[] oid[]", "> path path",
        "> pg_lsn pg_lsn", "> record record", "> text name", "> text text", "> tid tid", "> time time",
        "> timestamp date", "> timestamp timestamp", "> timestamp timestamptz", "> timestamptz date", "> timestamptz timestamp", "> timestamptz timestamptz",
        "> timetz timetz", "> tsquery tsquery", "> tsvector tsvector", "> uuid uuid", "> varbit varbit", "> xid8 xid8",
        ">= anyarray anyarray", ">= anyenum anyenum", ">= anymultirange anymultirange", ">= anyrange anyrange", ">= bit bit", ">= bool bool",
        ">= box box", ">= bpchar bpchar", ">= bytea bytea", ">= char char", ">= circle circle", ">= date date",
        ">= date timestamp", ">= date timestamptz", ">= float4 float4", ">= float4 float8", ">= float8 float4", ">= float8 float8",
        ">= inet inet", ">= int2 int2", ">= int2 int4", ">= int2 int8", ">= int4 int2", ">= int4 int4",
        ">= int4 int8", ">= int8 int2", ">= int8 int4", ">= int8 int8", ">= interval interval", ">= jsonb jsonb",
        ">= lseg lseg", ">= macaddr macaddr", ">= macaddr8 macaddr8", ">= money money", ">= name name", ">= name text",
        ">= numeric numeric", ">= oid oid", ">= oid[] oid[]", ">= path path", ">= pg_lsn pg_lsn", ">= record record",
        ">= text name", ">= text text", ">= tid tid", ">= time time", ">= timestamp date", ">= timestamp timestamp",
        ">= timestamp timestamptz", ">= timestamptz date", ">= timestamptz timestamp", ">= timestamptz timestamptz", ">= timetz timetz", ">= tsquery tsquery",
        ">= tsvector tsvector", ">= uuid uuid", ">= varbit varbit", ">= xid8 xid8", ">> anymultirange anymultirange", ">> anymultirange anyrange",
        ">> anyrange anymultirange", ">> anyrange anyrange", ">> bit int4", ">> box box", ">> circle circle", ">> inet inet",
        ">> int2 int4", ">> int4 int4", ">> int8 int4", ">> point point", ">> polygon polygon", ">>= inet inet",
        ">^ box box", ">^ point point", "? jsonb text", "?# box box", "?# line box", "?# line line",
        "?# lseg box", "?# lseg line", "?# lseg lseg", "?# path path", "?& jsonb text[]", "?- none line",
        "?- none lseg", "?- point point", "?-| line line", "?-| lseg lseg", "?| jsonb text[]", "?| none line",
        "?| none lseg", "?| point point", "?|| line line", "?|| lseg lseg", "@ none float4", "@ none float8",
        "@ none int2", "@ none int4", "@ none int8", "@ none numeric", "@-@ none lseg", "@-@ none path",
        "@> aclitem[] aclitem", "@> anyarray anyarray", "@> anymultirange anyelement", "@> anymultirange anymultirange", "@> anymultirange anyrange", "@> anyrange anyelement",
        "@> anyrange anymultirange", "@> anyrange anyrange", "@> box box", "@> box point", "@> circle circle", "@> circle point",
        "@> jsonb jsonb", "@> path point", "@> polygon point", "@> polygon polygon", "@> tsquery tsquery", "@? jsonb jsonpath",
        "@@ jsonb jsonpath", "@@ none box", "@@ none circle", "@@ none lseg", "@@ none polygon", "@@ text text",
        "@@ text tsquery", "@@ tsquery tsvector", "@@ tsvector tsquery", "@@@ tsquery tsvector", "@@@ tsvector tsquery", "^ float8 float8",
        "^ numeric numeric", "^@ text text", "| bit bit", "| inet inet", "| int2 int2", "| int4 int4",
        "| int8 int8", "| macaddr macaddr", "| macaddr8 macaddr8", "|&> box box", "|&> circle circle", "|&> polygon polygon",
        "|/ none float8", "|>> box box", "|>> circle circle", "|>> point point", "|>> polygon polygon", "|| anycompatible anycompatiblearray",
        "|| anycompatiblearray anycompatible", "|| anycompatiblearray anycompatiblearray", "|| anynonarray text", "|| bytea bytea", "|| jsonb jsonb", "|| text anynonarray",
        "|| text text", "|| tsquery tsquery", "|| tsvector tsvector", "|| varbit varbit", "||/ none float8", "~ bpchar text",
        "~ name text", "~ none bit", "~ none inet", "~ none int2", "~ none int4", "~ none int8",
        "~ none macaddr", "~ none macaddr8", "~ text text", "~* bpchar text", "~* name text", "~* text text",
        "~<=~ bpchar bpchar", "~<=~ text text", "~<~ bpchar bpchar", "~<~ text text", "~= box box", "~= circle circle",
        "~= point point", "~= polygon polygon", "~>=~ bpchar bpchar", "~>=~ text text", "~>~ bpchar bpchar", "~>~ text text",
        "~~ bpchar text", "~~ bytea bytea", "~~ name text", "~~ text text", "~~* bpchar text", "~~* name text",
        "~~* text text",
    ];

    // Declared after the array: static initializers run in textual order.
    private static readonly HashSet<string> Known = new(Entries.Select(Normalize), StringComparer.Ordinal);

    private static readonly HashSet<string> OperandTypes = new(
        Entries.SelectMany(static entry => entry.Split(' ').Skip(1)).Where(static type => type != None).Select(static type => RoutineTypeNames.Canonicalize(type).TrimEnd('[', ']')),
        StringComparer.Ordinal);

    /// <summary>
    /// True when <paramref name="name"/> (in comparison form, without array marks) is a <c>pg_catalog</c> type some built-in operator takes: PostgreSQL finds
    /// it before a type of the same name in any other schema.
    /// </summary>
    public static bool IsOperandType(string name) => OperandTypes.Contains(name);

    /// <summary>
    /// True when PostgreSQL has a built-in operator <paramref name="name"/> taking exactly <paramref name="leftType"/> and <paramref name="rightType"/>,
    /// each in comparison form (<see cref="RoutineTypeNames.Canonicalize"/>) or null for a missing operand.
    /// </summary>
    public static bool Has(string name, string? leftType, string? rightType)
        => Known.Contains(Entry(name, leftType ?? None, rightType ?? None));

    private const string None = "none";

    private static string Normalize(string entry)
    {
        var parts = entry.Split(' ');
        return Entry(parts[0], Operand(parts[1]), Operand(parts[2]));
    }

    // Stryker disable once Conditional : RoutineTypeNames.Canonicalize("none") is "none", so the two branches agree
    private static string Operand(string type) => type == None ? None : RoutineTypeNames.Canonicalize(type);

    private static string Entry(string name, string leftType, string rightType) => name + " " + leftType + " " + rightType;
}
