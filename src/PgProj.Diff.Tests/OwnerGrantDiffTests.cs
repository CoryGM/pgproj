using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-448: a live model's grants leave out what an owner holds on its own objects, so a project's grant to the owner is compared with
/// <see cref="DatabaseModel.OwnerPrivileges"/>: in effect when the owner holds it and stays the owner, and never something to revoke.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OwnerGrantDiffTests
{
    private const string Objects = "create table public.t (a integer); create sequence public.q; create function public.f(x integer) returns integer language sql as $$ select x $$; ";
    private const string Held = "grant select, insert on public.t to r; grant update (a) on public.t to r; grant usage on sequence public.q to r; grant execute on function public.f(integer) to r;";

    [TestMethod]
    [DataRow("")]
    [DataRow("grant select on public.t to r;")]
    [DataRow(Held)]
    [DataRow(Held + "alter table public.t owner to r; alter function public.f(integer) owner to r;")]
    public void WhatTheOwnerHoldsIsInEffectAndNeverRevoked(string project)
        => Assert.AreEqual((0, 0), Changes(project));

    [TestMethod]
    [DataRow("grant delete on public.t to r;", DisplayName = "a privilege the owner lacks")]
    [DataRow("grant select on public.t to other;", DisplayName = "another role")]
    [DataRow("grant select on public.t to r; alter table public.t owner to other;", DisplayName = "the table changes hands")]
    [DataRow("grant update (a) on public.t to r; alter table public.t owner to other;", DisplayName = "a column of it")]
    [DataRow("grant usage on sequence public.q to r; alter table public.t owner to other;", DisplayName = "a sequence its column may own")]
    [DataRow("grant execute on function public.f(integer) to r; alter function public.f(integer) owner to other;", DisplayName = "the function changes hands")]
    public void WhatTheOwnerDoesNotHoldOrLosesIsAdded(string project)
        => Assert.AreEqual((1, 0), Changes(project));

    private static (int Added, int Removed) Changes(string project)
    {
        var live = Build(Objects);
        var held = Build(Objects + Held);
        live.OwnerPrivileges = held.Grants.Values.SelectMany(grant => GrantExpansion.Expand(grant, held)).ToHashSet();
        var changes = new DiffEngine().Diff(live, Build(Objects + project));
        return (changes.Added.Count(static change => change.Node is GrantDefinition), changes.Removed.Count(static change => change.Node is GrantDefinition));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
