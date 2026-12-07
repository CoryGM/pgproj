CREATE INDEX orders_customer_idx ON shop.orders (customer_id);

CREATE INDEX orders_open_idx ON shop.orders (placed_at) WHERE status <> 'shipped';

CREATE UNIQUE INDEX customer_email_lower_idx ON shop.customer (lower(email));

CREATE INDEX product_title_idx ON shop.product (title, sku DESC);

CREATE INDEX audit_log_actor_idx ON public.audit_log (actor);
