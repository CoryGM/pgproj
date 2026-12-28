-- The schema the G-419 fuzzer edits by default: a small shop, with the kinds of object a project usually has and the dependencies between them.
CREATE SCHEMA shop;

CREATE TYPE shop.status AS ENUM ('new', 'paid', 'shipped');

CREATE DOMAIN shop.price AS numeric(12,2) CHECK (VALUE >= 0);

CREATE SEQUENCE shop.order_no START 1000;
