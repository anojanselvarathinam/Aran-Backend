START TRANSACTION;
ALTER TABLE public.audit_logs DROP CONSTRAINT ck_audit_logs_entity_type;

ALTER TABLE public.notifications DROP CONSTRAINT ck_notifications_type_module;

CREATE TABLE nearfix.complaints (
    complaint_id uuid NOT NULL,
    complainant_user_id uuid NOT NULL,
    idempotency_key uuid NOT NULL,
    complainant_role character varying(16) NOT NULL,
    category character varying(32) NOT NULL,
    description character varying(4000) NOT NULL,
    job_id uuid,
    related_job_issue_id uuid,
    related_rating_id uuid,
    status character varying(16) NOT NULL,
    final_response character varying(2000),
    created_at_utc timestamp with time zone NOT NULL,
    updated_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_complaints" PRIMARY KEY (complaint_id),
    CONSTRAINT ck_complaints_category CHECK (category IN ('PaymentIssue','CommissionIssue','UserBehaviour','FraudReport','TechnicalIssue','AccountIssue','Other')),
    CONSTRAINT ck_complaints_description CHECK (length(trim(description)) BETWEEN 3 AND 4000),
    CONSTRAINT ck_complaints_final_response CHECK ((status IN ('Pending','UnderReview') AND final_response IS NULL) OR (status IN ('Resolved','Rejected') AND final_response IS NOT NULL AND length(trim(final_response)) BETWEEN 3 AND 2000)),
    CONSTRAINT ck_complaints_references CHECK ((related_job_issue_id IS NULL AND related_rating_id IS NULL) OR (job_id IS NOT NULL AND NOT (related_job_issue_id IS NOT NULL AND related_rating_id IS NOT NULL))),
    CONSTRAINT ck_complaints_role CHECK (complainant_role IN ('Customer','Provider')),
    CONSTRAINT ck_complaints_status CHECK (status IN ('Pending','UnderReview','Resolved','Rejected')),
    CONSTRAINT "FK_complaints_job_issues_related_job_issue_id" FOREIGN KEY (related_job_issue_id) REFERENCES nearfix.job_issues (issue_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_complaints_job_ratings_related_rating_id" FOREIGN KEY (related_rating_id) REFERENCES nearfix.job_ratings (rating_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_complaints_jobs_job_id" FOREIGN KEY (job_id) REFERENCES nearfix.jobs (job_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_complaints_users_complainant_user_id" FOREIGN KEY (complainant_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

CREATE TABLE nearfix.complaint_history (
    history_id uuid NOT NULL,
    complaint_id uuid NOT NULL,
    actor_user_id uuid NOT NULL,
    previous_status character varying(16),
    new_status character varying(16) NOT NULL,
    admin_reason character varying(2000),
    user_response character varying(2000),
    created_at_utc timestamp with time zone NOT NULL,
    CONSTRAINT "PK_complaint_history" PRIMARY KEY (history_id),
    CONSTRAINT ck_complaint_history_reason CHECK ((new_status IN ('Pending','UnderReview') AND admin_reason IS NULL AND user_response IS NULL) OR (new_status IN ('Resolved','Rejected') AND admin_reason IS NOT NULL AND length(trim(admin_reason)) BETWEEN 3 AND 2000 AND user_response IS NOT NULL AND length(trim(user_response)) BETWEEN 3 AND 2000)),
    CONSTRAINT ck_complaint_history_status CHECK (new_status IN ('Pending','UnderReview','Resolved','Rejected') AND (previous_status IS NULL OR previous_status IN ('Pending','UnderReview'))),
    CONSTRAINT "FK_complaint_history_complaints_complaint_id" FOREIGN KEY (complaint_id) REFERENCES nearfix.complaints (complaint_id) ON DELETE RESTRICT,
    CONSTRAINT "FK_complaint_history_users_actor_user_id" FOREIGN KEY (actor_user_id) REFERENCES public.users (user_id) ON DELETE RESTRICT
);

ALTER TABLE public.audit_logs ADD CONSTRAINT ck_audit_logs_entity_type CHECK (entity_type IN ('User', 'Role', 'UserRole', 'UserProfile', 'Provider', 'ServiceCategory', 'TransportSetting', 'JobResolution', 'CommissionSetting', 'NearFixComplaint'));

ALTER TABLE public.notifications ADD CONSTRAINT ck_notifications_type_module CHECK ((notification_type = 'AccountUpdated' AND module = 'Shared') OR (notification_type = 'ServiceUpdated' AND module = 'NearFix') OR (notification_type = 'RequestUpdated' AND module = 'RescueLink') OR (notification_type IN ('NearFixBookingRequested','NearFixBookingAccepted','NearFixBookingRejected','NearFixBookingCancelled','NearFixBookingExpired','NearFixCancellationDeadlineReminder','NearFixStartRequested','NearFixStartApproved','NearFixStartRejected','NearFixStartReminder','NearFixStartExpired','NearFixWorkCompleted','NearFixCompletionConfirmed','NearFixServiceReminder','NearFixCompletionRejected','NearFixCompletionReviewDue','NearFixIssueReported','NearFixWorkResumed','NearFixAdminVerifiedCompletion','NearFixJobTerminated','NearFixPaymentRecorded','NearFixRatingAvailable','NearFixRatingPublished','NearFixComplaintSubmitted','NearFixComplaintUnderReview','NearFixComplaintResolved','NearFixComplaintRejected') AND module = 'NearFix'));

CREATE INDEX "IX_complaint_history_actor_user_id" ON nearfix.complaint_history (actor_user_id);

CREATE INDEX "IX_complaint_history_complaint_id_created_at_utc_history_id" ON nearfix.complaint_history (complaint_id, created_at_utc, history_id);

CREATE INDEX "IX_complaints_complainant_user_id_created_at_utc_complaint_id" ON nearfix.complaints (complainant_user_id, created_at_utc, complaint_id);

CREATE UNIQUE INDEX "IX_complaints_complainant_user_id_idempotency_key" ON nearfix.complaints (complainant_user_id, idempotency_key);

CREATE INDEX "IX_complaints_job_id" ON nearfix.complaints (job_id);

CREATE INDEX "IX_complaints_related_job_issue_id" ON nearfix.complaints (related_job_issue_id);

CREATE INDEX "IX_complaints_related_rating_id" ON nearfix.complaints (related_rating_id);

CREATE INDEX "IX_complaints_status_category_complainant_role_created_at_utc" ON nearfix.complaints (status, category, complainant_role, created_at_utc);

ALTER TABLE nearfix.complaints ENABLE ROW LEVEL SECURITY;
ALTER TABLE nearfix.complaint_history ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON nearfix.complaints, nearfix.complaint_history FROM PUBLIC;
CREATE FUNCTION nearfix.guard_complaint_history() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'Complaint history cannot be deleted.' USING ERRCODE = '42501';
    END IF;
    IF TG_TABLE_NAME = 'complaint_history' THEN
        RAISE EXCEPTION 'Complaint history cannot be changed.' USING ERRCODE = '42501';
    END IF;
    IF (NEW.complaint_id, NEW.complainant_user_id, NEW.idempotency_key,
        NEW.complainant_role, NEW.category, NEW.description, NEW.job_id,
        NEW.related_job_issue_id, NEW.related_rating_id, NEW.created_at_utc)
       IS DISTINCT FROM
       (OLD.complaint_id, OLD.complainant_user_id, OLD.idempotency_key,
        OLD.complainant_role, OLD.category, OLD.description, OLD.job_id,
        OLD.related_job_issue_id, OLD.related_rating_id, OLD.created_at_utc) THEN
        RAISE EXCEPTION 'Original complaint content cannot be changed.' USING ERRCODE = '42501';
    END IF;
    IF NOT ((OLD.status = 'Pending' AND NEW.status = 'UnderReview') OR
        (OLD.status = 'UnderReview' AND NEW.status IN ('Resolved','Rejected'))) THEN
        RAISE EXCEPTION 'Invalid complaint status transition.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END $body$;
CREATE TRIGGER trg_complaint_guard BEFORE UPDATE OR DELETE ON nearfix.complaints
    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_complaint_history();
CREATE TRIGGER trg_complaint_history_guard BEFORE UPDATE OR DELETE ON nearfix.complaint_history
    FOR EACH ROW EXECUTE FUNCTION nearfix.guard_complaint_history();

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261130125321_AddNearFixComplaints', '10.0.15');

COMMIT;

