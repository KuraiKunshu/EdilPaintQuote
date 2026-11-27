-- A webhook can claim only its existing request with its exact unpredictable ticket.
-- The internal 07:00 recovery processes queued jobs, never unsolicited cards.
WITH input AS (SELECT $1::jsonb AS data), candidate AS (
    SELECT request."CardId"
    FROM public."TrelloPhotoRequests" AS request CROSS JOIN input
    WHERE (request."Status" = 'pending'
       OR (request."Status" = 'processing' AND (request."StartedAtUtc" IS NULL OR request."StartedAtUtc" < now() - interval '15 minutes')))
      AND (data->>'mode' = 'recovery' OR
          (data->>'mode' = 'dispatch' AND request."CardId" = data->>'cardId'
           AND request."DispatchToken" = data->>'dispatchToken' AND length(request."DispatchToken") = 64))
      AND EXISTS (SELECT 1 FROM public."Quotes" AS quote
                  WHERE quote."TrelloCardId" = request."CardId" AND NOT quote."IsDeleted")
    ORDER BY request."RequestedAtUtc"
    FOR UPDATE OF request SKIP LOCKED
)
UPDATE public."TrelloPhotoRequests" AS request
SET "Status" = 'processing', "StartedAtUtc" = now(), "CompletedAtUtc" = NULL, "Error" = ''
FROM candidate
WHERE request."CardId" = candidate."CardId"
RETURNING request."CardId", request."RequestedAtUtc"::text AS "RequestedAtUtc", request."ExpectedAttachmentIdsJson",
    (SELECT "PayloadJson" FROM public."TrelloCards" WHERE "Id" = request."CardId") AS "PayloadJson";
