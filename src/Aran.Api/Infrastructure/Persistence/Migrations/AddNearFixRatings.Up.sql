START TRANSACTION;
ALTER TABLE public.notifications DROP CONSTRAINT ck_notifications_type_module;

CREATE TABLE nearfix.job_ratings (
    rating_id uuid NOT NULL,
    job_id uuid NOT NULL,
    reviewer_user_id uuid NOT NULL,
    reviewed_user_id uuid NOT NULL,
    provider_id uuid NOT NULL,
    direction character varying(32) NOT NULL,
    stars integer NOT NULL,
    review_text character varying(2000),
    submitted_at_utc timestamp with time zone NOT NULL,
    published_at_utc timestamp with time zone,
    moderation_status character varying(16) NOT NULL,
    reported_at_utc timestamp with time zone,
    reported_by_user_id uuid,
    report_reason character varying(1000),
    CONSTRAINT "PK_job_ratings" PRIMARY KEY (rating_id),
    CONSTRAINT ck_job_rating_direction CHECK (direction IN ('CustomerToProvider','ProviderToCustomer')),
    CONSTRAINT ck_job_rating_distinct_users CHECK (reviewer_user_id <> reviewed_user_id),
    CONSTRAINT ck_job_rating_moderation CHECK (moderation_status IN ('Clear','Reported','Hidden')),
    CONSTRAINT ck_job_rating_stars CHECK (stars BETWEEN 1 AND 5),
    CONSTRAINT ck_job_rating_text CHECK (review_text IS NULL OR char_length(review_text) BETWEEN 1 AND 2000),
    CONSTRAINT "FK_job_ratings_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.job_rating_moderation (
    moderation_id uuid NOT NULL,
    rating_id uuid NOT NULL,
    actor_user_id uuid NOT NULL,
    previous_status character varying(16) NOT NULL,
    new_status character varying(16) NOT NULL,
    reason character varying(1000) NOT NULL,
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_job_rating_moderation" PRIMARY KEY (moderation_id),
    CONSTRAINT "FK_job_rating_moderation_job_ratings_rating_id" FOREIGN KEY (rating_id) REFERENCES nearfix.job_ratings (rating_id) ON DELETE RESTRICT
);

ALTER TABLE public.notifications ADD CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished') AND module = 'NearFix'));

CREATE INDEX "IX_job_rating_moderation_rating_id_created_at_utc" ON nearfix.job_rating_moderation (rating_id, created_at_utc);

CREATE UNIQUE INDEX "IX_job_ratings_job_id_direction" ON nearfix.job_ratings (job_id, direction);

CREATE INDEX "IX_job_ratings_provider_id_direction_published_at_utc_moderati~" ON nearfix.job_ratings (provider_id, direction, published_at_utc, moderation_status);

CREATE INDEX "IX_job_ratings_reviewed_user_id_direction_published_at_utc_mod~" ON nearfix.job_ratings (reviewed_user_id, direction, published_at_utc, moderation_status);

ALTER TABLE nearfix.job_ratings ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.job_rating_moderation ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON nearfix.job_ratings, nearfix.job_rating_moderation FROM PUBLIC;
CREATE FUNCTION nearfix.guard_rating_history() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Rating history cannot be deleted.' USING ERRCODE = '42501';
    END IF;
    IF TG_TABLE_NAME = 'job_rating_moderation' THEN
        RAISE EXCEPTION 'Moderation history cannot be changed.' USING ERRCODE = '42501';
    END IF;
    IF (NEW.rating_id, NEW.job_id, NEW.reviewer_user_id, NEW.reviewed_user_id,
        NEW.provider_id, NEW.direction, NEW.stars, NEW.review_text, NEW.submitted_at_utc)
       IS DISTINCT FROM
       (OLD.rating_id, OLD.job_id, OLD.reviewer_user_id, OLD.reviewed_user_id,
        OLD.provider_id, OLD.direction, OLD.stars, OLD.review_text, OLD.submitted_at_utc)
       OR (OLD.published_at_utc IS NOT NULL AND
           NEW.published_at_utc IS DISTINCT FROM OLD.published_at_utc) THEN
        RAISE EXCEPTION 'Submitted rating cannot be changed.' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END $body$;
CREATE TRIGGER trg_rating_guard BEFORE UPDATE OR DELETE ON nearfix.job_ratings
    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_rating_history();
CREATE TRIGGER trg_rating_moderation_guard BEFORE UPDATE OR DELETE ON nearfix.job_rating_moderation
    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_rating_history();

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130122300_AddNearFixRatings', '10.0.15');

COMMIT;

START TRANSACTION;
CREATE INDEX "IX_job_ratings_reviewer_user_id" ON nearfix.job_ratings (reviewer_user_id);

ALTER TABLE nearfix.job_ratings ADD CONSTRAINT "FK_job_ratings_providers_provider_id" FOREIGN KEY (provider_id) REFERENCES nearfix.providers (provider_id) ON DELETE RESTRICT;

ALTER TABLE nearfix.job_ratings ADD CONSTRAINT "FK_job_ratings_users_reviewed_user_id" FOREIGN KEY (reviewed_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT;

ALTER TABLE nearfix.job_ratings ADD CONSTRAINT "FK_job_ratings_users_reviewer_user_id" FOREIGN KEY (reviewer_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130122424_AddNearFixRatingParticipantKeys', '10.0.15');

COMMIT;

