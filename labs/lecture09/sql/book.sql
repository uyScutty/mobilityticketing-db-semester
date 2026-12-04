-- Run in a Read Committed transaction. The caller owns COMMIT and ROLLBACK.
CREATE OR REPLACE FUNCTION lab09.book(
    p_request_id text,
    p_passenger_id text,
    p_trip_id text
)
RETURNS bigint
LANGUAGE plpgsql
VOLATILE
AS $$
DECLARE
    existing lab09.bookings%ROWTYPE;
    booking_id bigint;
BEGIN
    IF nullif(btrim(p_request_id), '') IS NULL
       OR nullif(btrim(p_passenger_id), '') IS NULL
       OR nullif(btrim(p_trip_id), '') IS NULL THEN
        RAISE EXCEPTION USING ERRCODE = '22023',
            MESSAGE = 'Request, passenger and trip IDs are required';
    END IF;

    -- Serialize only calls that reuse a request ID, even across different trips.
    PERFORM pg_advisory_xact_lock(hashtextextended('lab09.book:' || p_request_id, 0));
    SELECT * INTO existing FROM lab09.bookings WHERE request_id = p_request_id;
    IF FOUND THEN
        IF existing.passenger_id IS DISTINCT FROM p_passenger_id
           OR existing.trip_id IS DISTINCT FROM p_trip_id THEN
            RAISE EXCEPTION USING ERRCODE = 'P4502',
                MESSAGE = 'Request ID is already bound to another booking';
        END IF;
        RETURN existing.id;
    END IF;

    -- After a conflicting update commits, Read Committed rechecks this predicate.
    UPDATE lab09.trips
    SET reserved_seats = reserved_seats + 1
    WHERE id = p_trip_id AND status = 'Scheduled' AND reserved_seats < capacity;
    IF NOT FOUND THEN
        RAISE EXCEPTION USING ERRCODE = 'P4501',
            MESSAGE = format('No bookable seat on trip %s', p_trip_id);
    END IF;

    -- If this insert fails, PostgreSQL also rolls back the seat update.
    INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
    VALUES (p_request_id, p_passenger_id, p_trip_id)
    RETURNING id INTO booking_id;

    RETURN booking_id;
END;
$$;
