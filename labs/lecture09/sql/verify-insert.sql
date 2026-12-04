\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL READ COMMITTED;

-- Fail the booking insert itself, after the update has reserved the seat.
CREATE FUNCTION pg_temp.reject_booking_insert()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (SELECT reserved_seats FROM lab09.trips WHERE id = NEW.trip_id) <> 1 THEN
        RAISE EXCEPTION 'Expected the seat update before the booking insert';
    END IF;
    RAISE EXCEPTION USING ERRCODE = 'P4599', MESSAGE = 'Simulated booking insert failure';
END;
$$;

CREATE TRIGGER w45_test_reject_insert BEFORE INSERT ON lab09.bookings
FOR EACH ROW EXECUTE FUNCTION pg_temp.reject_booking_insert();

DO $$
BEGIN
    -- The exception block rolls back the failed call so we can inspect its effects.
    BEGIN
        PERFORM lab09.book('insert-failure', 'passenger-A', 'T-OTHER');
        RAISE EXCEPTION 'Expected the insert to fail';
    EXCEPTION WHEN SQLSTATE 'P4599' THEN
        RAISE NOTICE 'Expected booking insert failure observed after seat update (P4599)';
    END;

    IF (SELECT reserved_seats FROM lab09.trips WHERE id = 'T-OTHER') <> 0
       OR EXISTS (SELECT FROM lab09.bookings WHERE request_id = 'insert-failure') THEN
        RAISE EXCEPTION 'Failed insert left a seat reservation or booking';
    END IF;
    RAISE NOTICE 'PASS failed insert left 0 reserved seats and 0 bookings';
END;
$$;

ROLLBACK;
