import { useState, type FormEvent, type ReactNode } from "react";
import { Link, Navigate, useNavigate, useParams } from "react-router";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { api, ApiError } from "../api";
import { monthName } from "../format";
import { useMe } from "../session";
import { Failed, Field, Loading, Panel, useFieldErrors, useTitle } from "../ui";

type Municipality = { id: number; name: string; confirmed: boolean; cutoverYears: number; cutoverMonths: number; schoolStartMonth: number };

async function logout() {
  await api.post("/auth/logout");
  location.href = "/login";
}

/** Which step each field the server can complain about is asked on, so an error sends you back to it. */
const stepOf: Record<string, number> = { name: 0, municipalityId: 1, cutoverYears: 1, cutoverMonths: 1, schoolStartMonth: 1, contactEmail: 2 };
const steps = 3;

/** First visit: create your institution one question at a time, or join one you were invited to. */
export function Start() {
  useTitle("Kom i gang");
  const me = useMe();
  const municipalities = useQuery({ queryKey: ["municipalities"], queryFn: () => api.get<Municipality[]>("/api/municipalities") });
  const [step, setStep] = useState(0);
  const [name, setName] = useState("");
  const [municipalityId, setMunicipalityId] = useState("");
  const [contactEmail, setContactEmail] = useState<string | null>(null);
  const [cutoverYears, setCutoverYears] = useState(2);
  const [cutoverMonths, setCutoverMonths] = useState(11);
  const [schoolStartMonth, setSchoolStartMonth] = useState(8);
  const [busy, setBusy] = useState(false);
  const errors = useFieldErrors();
  const qc = useQueryClient();
  const navigate = useNavigate();

  if (me.isPending) return <main className="wrap"><Loading /></main>;
  if (!me.data?.signedIn) return <Navigate to="/login" replace />;
  if (me.data.institution) return <Navigate to="/" replace />;

  const chosen = municipalities.data?.find((m) => String(m.id) === municipalityId);
  const email = contactEmail ?? me.data.email ?? "";
  const first = (me.data.name ?? "").split(/[ @]/)[0];
  const firstName = first ? first[0].toUpperCase() + first.slice(1) : "";

  const create = async () => {
    errors.clear();
    setBusy(true);
    try {
      await api.post("/api/institutions", {
        name,
        municipalityId: municipalityId ? Number(municipalityId) : null,
        contactEmail: email,
        cutoverYears: chosen?.confirmed ? chosen.cutoverYears : cutoverYears,
        cutoverMonths: chosen?.confirmed ? chosen.cutoverMonths : cutoverMonths,
        schoolStartMonth: chosen?.confirmed ? chosen.schoolStartMonth : schoolStartMonth,
      });
      await qc.invalidateQueries({ queryKey: ["me"] });
      navigate("/", { replace: true });
    } catch (err) {
      errors.handle(err);
      // Go back to the first step with a problem.
      if (err instanceof ApiError) {
        const bad = Object.keys(err.fields).filter((k) => k in stepOf).map((k) => stepOf[k]);
        if (bad.length) setStep(Math.min(...bad));
      }
    } finally {
      setBusy(false);
    }
  };

  const onSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (step < steps - 1) setStep(step + 1);
    else void create();
  };

  return (
    <main className="wrap">
      <div className="calm-page">
        <div className="wizard-top">
          {step > 0 ? (
            <button type="button" className="btn link" onClick={() => setStep(step - 1)}>‹ Tilbage</button>
          ) : (
            <button type="button" className="btn link" onClick={logout}>Log ud</button>
          )}
          <span className="hint"><b>{step + 1} af {steps}</b></span>
        </div>
        <div className="progress" aria-hidden="true">
          {Array.from({ length: steps }, (_, i) => <span key={i} className={i <= step ? "on" : ""} />)}
        </div>

        {step === 0 && me.data.invitations && me.data.invitations.length > 0 && (
          <Panel title="Du er inviteret">
            {me.data.invitations.map((i) => (
              <div className="row" key={i.token}>
                <span className="grow">{i.institutionName}</span>
                <Link className="btn primary" to={`/invitation/${i.token}`}>Bliv en del af {i.institutionName}</Link>
              </div>
            ))}
          </Panel>
        )}

        <form className="calm-form" onSubmit={onSubmit}>
          {step === 0 && (
            <Question
              kicker={firstName ? `Velkommen, ${firstName}` : "Velkommen"}
              title="Hvad hedder jeres institution?"
              hint="Navnet står på tilmeldingssiden, som forældrene ser."
            >
              <Field label="Institutionens navn" name="name" error={errors.errors.name}>
                <input id="name" className="big-input" autoComplete="organization" required autoFocus value={name} onChange={(e) => setName(e.target.value)} placeholder="Fx Mariehønen" />
              </Field>
            </Question>
          )}

          {step === 1 && (
            <Question title="Hvilken kommune ligger I i?" hint="Kommunen bestemmer, hvornår børn skifter til børnehave og starter i skole.">
              <Field label="Kommune" name="municipalityId" error={errors.errors.municipalityId}>
                {municipalities.error ? <Failed error={municipalities.error} /> : (
                  <select id="municipalityId" className="big-input" value={municipalityId} onChange={(e) => setMunicipalityId(e.target.value)} required autoFocus>
                    <option value="">Vælg kommune</option>
                    {municipalities.data?.map((m) => <option key={m.id} value={m.id}>{m.name}</option>)}
                  </select>
                )}
              </Field>
              {chosen?.confirmed && (
                <p className="hint">
                  {chosen.name}: børnehave fra {chosen.cutoverYears} år og {chosen.cutoverMonths} mdr., skolestart i {monthName(chosen.schoolStartMonth)}.
                </p>
              )}
              {chosen && !chosen.confirmed && (
                <div className="soft-box">
                  <p className="hint">I er de første i {chosen.name} Kommune. Reglerne gælder alle institutioner i kommunen, så tjek dem.</p>
                  <div className="grid">
                    <Field label="Overgang til børnehave ved alder" name="cutoverYears" error={errors.errors.cutoverYears}>
                      <div className="inline">
                        <input id="cutoverYears" type="number" min={1} max={4} value={cutoverYears} onChange={(e) => setCutoverYears(Number(e.target.value))} style={{ width: "5rem" }} /> år
                        <input type="number" min={0} max={11} value={cutoverMonths} onChange={(e) => setCutoverMonths(Number(e.target.value))} style={{ width: "5rem" }} aria-label="Måneder" /> mdr.
                      </div>
                    </Field>
                    <Field label="Skolestart" name="schoolStartMonth">
                      <select id="schoolStartMonth" value={schoolStartMonth} onChange={(e) => setSchoolStartMonth(Number(e.target.value))}>
                        {Array.from({ length: 12 }, (_, i) => <option key={i} value={i + 1}>{monthName(i + 1)}</option>)}
                      </select>
                    </Field>
                  </div>
                </div>
              )}
            </Question>
          )}

          {step === 2 && (
            <Question title="Hvor kan forældre skrive til jer?" hint="Vi har sat din egen adresse ind. Du kan ændre den senere.">
              <Field label="E-mail forældre kan skrive til" name="contactEmail" error={errors.errors.contactEmail}>
                <input id="contactEmail" className="big-input" type="email" required autoFocus value={email} onChange={(e) => setContactEmail(e.target.value)} />
              </Field>
            </Question>
          )}

          <div className="calm-actions">
            {errors.message && <p className="error">{errors.message}</p>}
            {step === 0 && <p className="soft-box hint">Tre korte spørgsmål. Under 2 minutter.</p>}
            <button className="btn primary big" type="submit" disabled={busy}>
              {step < steps - 1 ? "Næste" : busy ? "Opretter…" : "Opret institution"}
            </button>
          </div>
        </form>
      </div>
    </main>
  );
}

function Question(props: { kicker?: string; title: string; hint: string; children: ReactNode }) {
  return (
    <div className="calm-body">
      {props.kicker && <p className="kicker">{props.kicker}</p>}
      <h1>{props.title}</h1>
      <p className="muted lead-s">{props.hint}</p>
      {props.children}
    </div>
  );
}

/** A colleague opens the invitation link and logs in with the e-mail address they were invited with. */
export function InvitationPage() {
  useTitle("Invitation");
  const { token } = useParams();
  const me = useMe();
  const inv = useQuery({
    queryKey: ["invitation", token],
    queryFn: () => api.get<{ institutionName: string; invitedEmail: string; matches: boolean }>(`/api/invitations/${token}`),
    enabled: !!me.data?.signedIn,
  });
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<string | null>(null);

  if (me.isPending) return <main className="wrap"><Loading /></main>;
  if (!me.data?.signedIn) return <Navigate to={`/login?returnUrl=${encodeURIComponent(`/invitation/${token}`)}`} replace />;

  return (
    <main className="wrap">
      <div className="narrow">
        <h1>Invitation</h1>
        {inv.isPending && <Loading />}
        {inv.error && <p className="error">Invitationen findes ikke eller er udløbet. Bed om en ny.</p>}
        {inv.data && !inv.data.matches && (
          <>
            <p className="error">Invitationen er sendt til {inv.data.invitedEmail}, men du er logget ind som {me.data.email}. Log ud og log ind med den rigtige konto.</p>
            <button className="btn" onClick={logout}>Log ud</button>
          </>
        )}
        {inv.data?.matches && (
          <>
            <p>Du er inviteret til at hjælpe med at drive <b>{inv.data.institutionName}</b> i Systematikken.</p>
            {error && <p className="error">{error}</p>}
            <button
              className="btn primary big"
              onClick={async () => {
                try {
                  await api.post(`/api/invitations/${token}/accept`);
                  await qc.invalidateQueries();
                  navigate("/", { replace: true });
                } catch (e) {
                  setError(e instanceof Error ? e.message : "Noget gik galt.");
                }
              }}
            >
              Bliv en del af {inv.data.institutionName}
            </button>
          </>
        )}
      </div>
    </main>
  );
}
