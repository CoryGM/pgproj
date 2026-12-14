CREATE TABLE shop.customer (
    id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email text NOT NULL UNIQUE,
    name varchar(100),
    created_at timestamp NOT NULL DEFAULT now(),
    score smallint DEFAULT 0,
    CHECK (score >= 0)
);

CREATE TABLE shop.product (
    id bigint PRIMARY KEY,
    sku varchar(40) NOT NULL,
    title text NOT NULL,
    price shop.price NOT NULL,
    weight numeric(8,3),
    tags text[],
    active boolean NOT NULL DEFAULT true,
    title_lower text GENERATED ALWAYS AS (lower(title)) STORED,
    CONSTRAINT product_sku_key UNIQUE (sku)
);

CREATE TABLE shop.orders (
    id integer PRIMARY KEY DEFAULT nextval('shop.order_no'),
    customer_id integer NOT NULL REFERENCES shop.customer (id) ON DELETE CASCADE,
    status shop.status NOT NULL DEFAULT 'new',
    placed_at timestamptz,
    note text,
    total numeric(12,2) DEFAULT 0 CHECK (total >= 0)
);

CREATE TABLE shop.order_line (
    order_id integer NOT NULL REFERENCES shop.orders (id),
    line_no smallint NOT NULL,
    product_id bigint NOT NULL REFERENCES shop.product (id),
    qty integer NOT NULL DEFAULT 1 CHECK (qty > 0),
    unit_price numeric(12,2) NOT NULL,
    PRIMARY KEY (order_id, line_no)
);

CREATE TABLE public.audit_log (
    id bigserial PRIMARY KEY,
    happened_at timestamptz NOT NULL DEFAULT now(),
    actor text,
    detail jsonb
);

COMMENT ON TABLE shop.orders IS 'one row per order';
COMMENT ON COLUMN shop.customer.email IS 'the login';
