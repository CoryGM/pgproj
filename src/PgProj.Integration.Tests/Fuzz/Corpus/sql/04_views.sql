CREATE VIEW shop.order_totals AS
    SELECT o.id, o.customer_id, sum(l.qty * l.unit_price) AS total, count(*) AS lines
    FROM shop.orders o JOIN shop.order_line l ON l.order_id = o.id
    GROUP BY o.id, o.customer_id;

CREATE VIEW shop.customer_summary AS
    SELECT c.id, c.email, c.name, coalesce(sum(t.total), 0) AS spent
    FROM shop.customer c LEFT JOIN shop.order_totals t ON t.customer_id = c.id
    GROUP BY c.id, c.email, c.name;

CREATE MATERIALIZED VIEW shop.product_stats AS
    SELECT p.id, p.title, count(l.order_id) AS times_ordered
    FROM shop.product p LEFT JOIN shop.order_line l ON l.product_id = p.id
    GROUP BY p.id, p.title;
