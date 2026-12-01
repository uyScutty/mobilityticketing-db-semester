
DROP INDEX IF EXISTS lab08.idx_trips_route;

CREATE INDEX idx_trips_scheduled_search
ON lab08.trips (route_id, scheduled_departure_utc, id)
WHERE status = 'Scheduled';