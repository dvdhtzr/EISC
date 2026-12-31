using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EI.Data.Migrations;

// The coordinator of the case files documents of the evaluation packet too, under the rules of the evaluators.
[DbContext(typeof(EiscDbContext))]
[Migration("20270110090000_CoordinatorPacket")]
public sealed class CoordinatorPacket : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$
            DECLARE x record; v_text text:=pg_get_functiondef('eisc_mde_packet_context(mde_packet_principal,text,text,boolean)'::regprocedure); v_new text;
            BEGIN
                FOR x IN SELECT * FROM (VALUES
                    ('THEN ''supervisor'' ELSE ''evaluator'' END;','THEN ''supervisor'' WHEN EXISTS (SELECT 1 FROM public."case" c
                        WHERE c.agency_id=m.agency_id AND c.id=p_case AND c.assigned_coordinator_id=m.actor_id)
                        THEN ''coordinator'' ELSE ''evaluator'' END;'),
                    ('THEN ''documents_review'' ELSE ''evaluation'' END;','THEN ''documents_review'' WHEN required_role=''coordinator''
                        THEN ''events'' ELSE ''evaluation'' END;')) v(old_text,new_text) LOOP
                    v_new:=replace(v_text,x.old_text,x.new_text);
                    IF length(v_new)-length(v_text)<>length(x.new_text)-length(x.old_text)
                    THEN RAISE EXCEPTION 'The packet context has an unexpected definition'; END IF;
                    v_text:=v_new;
                END LOOP;
                EXECUTE v_text;
            END $$;

            -- Who this account is on the case. An evaluator works on the evaluation and files, the coordinator only files.
            DROP FUNCTION eisc_packet_access(text,text,text);
            CREATE FUNCTION eisc_packet_access(p_agency text,p_actor text,p_case text,OUT person text,OUT is_open boolean,OUT evaluates boolean,
                OUT files boolean,OUT reviews boolean,OUT files_consent boolean,OUT reviews_consent boolean)
            LANGUAGE plpgsql SET search_path=pg_catalog,public,pg_temp AS $$
            DECLARE v_now timestamptz:=clock_timestamp(); v_held text[]; v_coordinates boolean;
            BEGIN
                SELECT u.person_id,c.status='open',c.assigned_coordinator_id=u.id,ARRAY(SELECT x.role||':'||x.scope FROM public.assignment x
                        WHERE x.agency_id=c.agency_id AND x.case_id=c.id AND x.agency_user_id=u.id AND x.role=ANY(u.roles)
                          AND x."start"<=v_now AND (x."end" IS NULL OR x."end">v_now))
                    INTO person,is_open,v_coordinates,v_held
                FROM public.user_account u JOIN public."case" c ON c.agency_id=u.agency_id AND c.id=p_case
                WHERE u.agency_id=p_agency AND u.id=p_actor AND u.disabled_at IS NULL
                  AND u.argon2_hash IS NOT NULL AND u.totp_secret IS NOT NULL;
                v_coordinates:=coalesce(v_coordinates AND 'coordinator:events'=ANY(v_held),false);
                evaluates:=coalesce('evaluator:evaluation'=ANY(v_held),false);
                files:=evaluates OR v_coordinates;
                reviews:=coalesce('supervisor:documents_review'=ANY(v_held),false);
                IF NOT files AND NOT reviews THEN RAISE EXCEPTION 'Current packet access required' USING ERRCODE='42501'; END IF;
                files_consent:=evaluates AND 'evaluator:consents'=ANY(v_held) OR v_coordinates AND 'coordinator:consents'=ANY(v_held);
                reviews_consent:=reviews AND 'supervisor:consents'=ANY(v_held);
            END $$;
            REVOKE ALL ON FUNCTION eisc_packet_access(text,text,text) FROM PUBLIC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to undo this migration.");
}
