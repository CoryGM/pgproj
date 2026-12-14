# The harness, pgproj, psql, pg_dump and pgbench in one image: the newest supported client works with every server under test.
FROM postgres:18
RUN apt-get update -qq && apt-get install -y -qq --no-install-recommends python3 python3-psycopg2 >/dev/null && rm -rf /var/lib/apt/lists/*
ENTRYPOINT []
