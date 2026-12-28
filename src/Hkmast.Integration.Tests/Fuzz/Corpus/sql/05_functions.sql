CREATE FUNCTION shop.line_total(qty integer, price numeric) RETURNS numeric
    LANGUAGE sql IMMUTABLE
    AS $$ SELECT qty * price $$;

CREATE FUNCTION shop.touch_order() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
    NEW.placed_at := coalesce(NEW.placed_at, now());
    RETURN NEW;
END
$$;

CREATE TRIGGER orders_touch BEFORE INSERT OR UPDATE ON shop.orders
    FOR EACH ROW EXECUTE FUNCTION shop.touch_order();

CREATE FUNCTION public.customer_count() RETURNS bigint
    LANGUAGE sql STABLE
    AS $$ SELECT count(*) FROM shop.customer $$;
