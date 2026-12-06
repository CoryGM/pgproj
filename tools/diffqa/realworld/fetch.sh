#!/usr/bin/env bash
# Downloads the real-world schemas the QA sweep uses into $RW_DATA (default: tools/diffqa/work/realworld/rw-data,
# which is not tracked: the files are other projects' work, under their own licences, and are not part of this repository).
# Every source is pinned to a commit or tag, and every file is checked against the SHA-256 it had when the sweep was
# first run (2026-10-15), so a future run tests the same bytes. Needs curl, python, and sha256sum.
# Usage: fetch.sh [name ...]   (names as in the table below; none means all)
set -eu
pw() { (cd "$1" && { pwd -W 2>/dev/null || pwd; }); }  # a Windows path under Git Bash, which docker, python, and the CLI need
here=$(pw "$(dirname "$0")")
data=${RW_DATA:-$here/../work/realworld/rw-data}
mkdir -p "$data"
data=$(pw "$data")
gh_raw() { echo "https://raw.githubusercontent.com/$1/$2/$3"; }

# name | url | sha256 of the file
sources=(
"adventureworks|$(gh_raw lorint/AdventureWorks-for-Postgres b474991f0df1c4bf55ca4735eb0254ca0709eed2 install.sql)|27f71c99365aa5f44dba5d3b7ca092a654fcf50e6931c4dbe96ba2a13f8b7e0e"
"chinook|$(gh_raw lerocha/chinook-database 7f67772503d71ba90f19283c38e93923addb43fa ChinookDatabase/DataSources/Chinook_PostgreSql.sql)|e3fde5c1a5b51a2a91429a702c9ca6e69ba56e6c7f5e112724d70c3d03db695e"
"gitlab|$(gh_raw gitlabhq/gitlabhq b5f500282b2873417ba6b0e6e198f5a862111aa0 db/structure.sql)|ac395b890e4a4a4271394f417dc35073cc30df65586a2607642e58181b9780a8"
"northwind|$(gh_raw pthom/northwind_psql cd0ef28d66369fbe177778e604e4be0f153c9e5c northwind.sql)|0ee30c01ba282f7194f38bf7f99cd6be0470b7ee5f67d0f7ca41fb058d735e0c"
"osm|$(gh_raw openstreetmap/openstreetmap-website 192394b35ba2725b32315c5bc3722cae95661bef db/structure.sql)|daca3633ffcec2cdaab81c139ba9ac6e2ab4ddb738810e2ef04c903aa7e2db00"
"pagila|$(gh_raw devrimgunduz/pagila ce6e114236bb828e5ec0dc835f65f1bf1b9179f5 pagila-schema.sql)|071ee940a73c8f4fad2997185788065291607e2c55559e3747959e8275391536"
"plausible|$(gh_raw plausible/analytics 598928e7db29844a5cab37a396c567d1dae07c1b priv/repo/structure.sql)|175f8b5af1935edcc9094bfbdfb53395ab479c382ce54203906dd998342c15c4"
"supabase|$(gh_raw supabase/postgres 8b0ef1ef942e18493bf5c89087eff7b030c0e26d migrations/schema-17.sql)|213abc5ef3fabc5fc6a13e5b1020cab7e039f6488c8f2936806f7fc838e80a48"
"synapse|$(gh_raw element-hq/synapse 98735bc6db96a67542e52278f74f38b1480e329a synapse/storage/schema/main/full_schemas/72/full.sql.postgres)|93ee08d4584d15a23b0cc08e903dfed50818f559e4a66642a756cc204fbb8d37"
"synapse54|$(gh_raw element-hq/synapse v1.30.0 synapse/storage/databases/main/schema/full_schemas/54/full.sql.postgres)|cadfbe06c6cddbbeb6753fa12f554881a880ca410d39997ca9a4cade0b7f4171"
"temporal|$(gh_raw temporalio/temporal 1872297dceb4f82309ef3ba0922c688212417e34 schema/postgresql/v12/temporal/schema.sql)|1b0d5e8f40a26fce3e355802ebffc9fe917b121b7af095784135bb5eb8873fa6"
# Small hand-written schemas (added 2026-12-06): an application's own SQL, not a pg_dump file.
"starter|$(gh_raw graphile/starter 5f377879c06cf26b36946d23a31d885abc82dfc6 @app/db/migrations/committed/000001.sql)|9fcd0f4d588fa23277969d8cd68e7c4edfa313d6d57ba6d508d49ddd98f837da"
"sbslack|$(gh_raw supabase/supabase 9140cc71a49e5d90fd83ce740655bb5c661ec2ff examples/slack-clone/nextjs-slack-clone/full-schema.sql)|61708544d7eb0abc68e5abb75ca25d34b1da52f45934ad86f4cb6c5bb3ad4a23"
"sbtodo|$(gh_raw supabase/supabase 9140cc71a49e5d90fd83ce740655bb5c661ec2ff examples/todo-list/nextjs-todo-list/supabase/migrations/20230712094349_init.sql)|9845b3a3b5d7afb18681244dc5a662d31bdcb23f2f66ff802978f0fc5d0b0c6b"
"listmonk|$(gh_raw knadh/listmonk 185b0a6fd2a939bb8590900f16f2e3aa7b2e0e48 schema.sql)|215cfaf6b657da9a3620a3cffb0dd0cae23b7519d2c63e1fc51e7628c65d8cc2"
"guacamole|$(gh_raw apache/guacamole-client ea4a4b50d8447b0973d9643ec7a8fb09744d2e48 extensions/guacamole-auth-jdbc/modules/guacamole-auth-jdbc-postgresql/schema/001-create-schema.sql)|eb76aa7ff5da08bb6e4ec48af01c1368dda93134f570a926e1fc820c086ab62f"
"pdns|$(gh_raw PowerDNS/pdns b018089af8f7fdd9b3cfbaa8ec5026ba597f93b1 modules/gpgsqlbackend/schema.pgsql.sql)|7d518cc69e3fe0bc9337ff83d98b33e033d9ac73b8f12deae7616b936cb7ed64"
"ttrss|$(gh_raw tt-rss/tt-rss 26d6e7710029be8c71f250e53aadfd68b8f01488 sql/pgsql/schema.sql)|16c5b4cba38e3523adb1e194f9e433e1b82d61b5acc694450f1d2dc4c653251d"
"quartz|$(gh_raw quartz-scheduler/quartz 741ccc3cff96a32e4ab07d69624eaaa534624245 quartz/src/main/resources/org/quartz/impl/jdbcjobstore/tables_postgres.sql)|60d22e05e00203702f18f835916c75270aeb6828e7051bb81dd87ebd7bf6a943"
"springbatch|$(gh_raw spring-projects/spring-batch ad544a2afd9553e4a8659ee86a152451cd607bb5 spring-batch-core/src/main/resources/org/springframework/batch/core/schema-postgresql.sql)|f2ac75cae966e4eb1cd97ee6b11f130495b7109153754a7983befb87614d6e38"
)
# Schemas kept in several files, each joined in the order given with a blank line after each: name | repository | commit | directory | files | sha256.
joined=(
"forum|graphile/examples|67d34c4d22b72544fa134eb714610adb0ed73d3d|db|100_jobs 200_schemas 300_utils 400_users 700_forum|0e8763ecc290b34aad4371140ec787df5fad93437eb76688e28f76573c6632cc"
"sbpartitions|supabase/supabase|9140cc71a49e5d90fd83ce740655bb5c661ec2ff|examples/enterprise-patterns/partitions/supabase/migrations|20000101003625_sales 20000101003626_customers 20000101003627_products|acf57b9bb7fb6a6f7d5a59d4ca294185892ab183f4eecce2a45ffcc04a33b1cb"
)
# MusicBrainz has no single file: its admin/sql files, joined in this order with a blank line after each.
mb_commit=7224306c92bbc23dfd2ee2cbc78977a9f91fafee
mb_files=(CreateTypes CreateTables CreateFunctions CreatePrimaryKeys CreateIndexes CreateFKConstraints CreateViews CreateTriggers)
mb_sha=881b2412840dcf0cdf470defa93360be48365f05e486f2c1e32f7ddb4f139c46

WANT=("$@")
check() { # file expected-sha
  local got; got=$(sha256sum "$1" | cut -d' ' -f1)
  if [ "$got" != "$2" ]; then echo "MISMATCH $1: expected $2, got $got" >&2; return 1; fi
  echo "ok $(basename "$1")"
}
selected() { [ ${#WANT[@]} -eq 0 ] && return 0; for w in "${WANT[@]}"; do [ "$w" = "$1" ] && return 0; done; return 1; }

for row in "${sources[@]}"; do
  IFS='|' read -r name url sha <<<"$row"
  selected "$name" || continue
  if [ -s "$data/$name.sql" ] && [ "$(sha256sum "$data/$name.sql" | cut -d' ' -f1)" = "$sha" ]; then echo "ok $name.sql (already there)"; continue; fi
  curl -sfL -m 120 -o "$data/$name.sql" "$url" && check "$data/$name.sql" "$sha"
done
for row in "${joined[@]}"; do
  IFS='|' read -r name repo commit dir files sha <<<"$row"
  selected "$name" || continue
  if [ -s "$data/$name.sql" ] && [ "$(sha256sum "$data/$name.sql" | cut -d' ' -f1)" = "$sha" ]; then echo "ok $name.sql (already there)"; continue; fi
  : > "$data/$name.sql"
  for f in $files; do curl -sfL -m 120 "$(gh_raw "$repo" "$commit" "$dir/$f.sql")" >> "$data/$name.sql"; echo >> "$data/$name.sql"; done
  check "$data/$name.sql" "$sha"
done
if selected musicbrainz; then
  if [ -s "$data/musicbrainz.sql" ] && [ "$(sha256sum "$data/musicbrainz.sql" | cut -d' ' -f1)" = "$mb_sha" ]; then echo "ok musicbrainz.sql (already there)"; else
    : > "$data/musicbrainz.sql"
    for f in "${mb_files[@]}"; do
      curl -sfL -m 120 "https://raw.githubusercontent.com/metabrainz/musicbrainz-server/$mb_commit/admin/sql/$f.sql" >> "$data/musicbrainz.sql"; echo >> "$data/musicbrainz.sql"
    done
    check "$data/musicbrainz.sql" "$mb_sha"
  fi
fi

# Variants the sweep loads instead of the originals (the originals load into the wrong database or need a server the image lacks).
python - "$data" <<'PY'
import hashlib, os, sys
d = sys.argv[1]
def rd(n):
    p = os.path.join(d, n)
    if not os.path.exists(p):
        print('missing ' + n)
        return None
    return open(p, encoding='utf-8', newline='').read()
def wr(n, s, sha):
    open(os.path.join(d, n), 'w', encoding='utf-8', newline='').write(s)
    got = hashlib.sha256(s.encode('utf-8')).hexdigest()
    print(('ok ' if got == sha else 'MISMATCH ') + n)
# Chinook's script does DROP/CREATE DATABASE chinook and \c chinook, so it loads into a database of its own.
s = rd('chinook.sql')
if s is not None:
    drop = {'DROP DATABASE IF EXISTS chinook;', 'CREATE DATABASE chinook;', '\c chinook;'}
    wr('chinook_fixed.sql', ''.join(l for l in s.splitlines(True) if l.strip() not in drop),
       'c1c06b968d4061aab3fd72215ad814d9c80cc15e400b8b9f880f0d90f99a07fe')
# MusicBrainz: the objects its installer makes outside SQL (cube, earthdistance, the collation, the schema), and no BEGIN/COMMIT.
s = rd('musicbrainz.sql')
if s is not None:
    pre = ("CREATE EXTENSION IF NOT EXISTS cube; CREATE EXTENSION IF NOT EXISTS earthdistance;\n"
           "CREATE COLLATION musicbrainz (provider = icu, locale = '@colCaseFirst=lower;colNumeric=yes');\n")
    body = ''.join(l for l in s.splitlines(True) if l.strip() not in ('BEGIN;', 'COMMIT;'))
    body = body.replace('SET search_path = musicbrainz, public;', 'SET search_path = public;').replace('COLLATE musicbrainz.musicbrainz', 'COLLATE public.musicbrainz')
    wr('musicbrainz2.sql', pre + body, '94655927b304b1de31aa031128b0598e30213c6d2fd3a9cc07c2bdfc339e19ce')
# Graphile Starter: graphile-migrate fills in the roles (:DATABASE_OWNER, :DATABASE_VISITOR), which runall.sh creates on the server as starter_owner and
# starter_visitor, and its afterReset.sql creates the extensions before the migration.
s = rd('starter.sql')
if s is not None:
    pre = ('CREATE EXTENSION IF NOT EXISTS "uuid-ossp" WITH SCHEMA public;\nCREATE EXTENSION IF NOT EXISTS citext WITH SCHEMA public;\n'
           'CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA public;\n')
    wr('starter2.sql', pre + s.replace(':DATABASE_OWNER', 'starter_owner').replace(':DATABASE_VISITOR', 'starter_visitor'), '3ead2193a72aab4e0c3131c88f397ff740af9bc8fe06ed7bab33bdc8af9d9d36')
# The Supabase examples use Supabase's auth schema and the extensions schema, which a Supabase project has before them: a stub of what they use.
auth = ("CREATE SCHEMA auth;\nCREATE TABLE auth.users (id uuid PRIMARY KEY, email text);\n"
        "CREATE FUNCTION auth.uid() RETURNS uuid LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('request.jwt.claim.sub', true), '')::uuid $$;\n"
        "CREATE FUNCTION auth.role() RETURNS text LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('request.jwt.claim.role', true), '') $$;\n"
        "CREATE FUNCTION auth.jwt() RETURNS jsonb LANGUAGE sql STABLE AS $$ SELECT coalesce(nullif(current_setting('request.jwt.claims', true), ''), '{}')::jsonb $$;\n"
        'CREATE SCHEMA extensions;\nCREATE EXTENSION IF NOT EXISTS "uuid-ossp" WITH SCHEMA extensions;\n')
# The slack example's last policy lacks its semicolon (`using (true)` then the next `create`), which PostgreSQL refuses as pgproj does: it is put back, so the
# rest of the file is tested too. runall.sh creates the roles they grant to (authenticated, anon, supabase_auth_admin).
for name, sha, fix in (('sbslack', 'a5a4ae5e1de6166f8aead9d9f0f6abf9ddffecd68ca8c510fcb2b5b89416a6d6', ('using (true)\n\n\n/**', 'using (true);\n\n\n/**')),
                       ('sbtodo', '3a6e375c4f64b35b3683f0a5ff2837c9f5565a65b002840d35e9705601f19e85', None)):
    s = rd(name + '.sql')
    if s is not None:
        if fix is not None:
            assert fix[0] in s, name + ': the line to repair was not found'
            s = s.replace(fix[0], fix[1])
        wr(name + '2.sql', auth + s, sha)
# The PostGraphile forum example's tables use citext, which its setup creates before these files.
s = rd('forum.sql')
if s is not None:
    wr('forum2.sql', 'CREATE EXTENSION IF NOT EXISTS citext WITH SCHEMA public;\n' + s, 'e7ddcbf59ac6235daee309c24faccc39d5381c92f070bec76a69e334e1da9682')
# Supabase: the vault extension is not in the pgvector image.
s = rd('supabase.sql')
if s is not None:
    drop = {'-- Name: supabase_vault; Type: EXTENSION; Schema: -; Owner: -', 'CREATE EXTENSION IF NOT EXISTS supabase_vault WITH SCHEMA vault;',
            '-- Name: EXTENSION supabase_vault; Type: COMMENT; Schema: -; Owner: -', "COMMENT ON EXTENSION supabase_vault IS 'Supabase Vault Extension';"}
    wr('supabase2.sql', ''.join(l for l in s.splitlines(True) if l.strip() not in drop),
       '2a61a93eacceafcff7b99db9547ef732cc58f480faec248419a8bb44b6178811')
PY
