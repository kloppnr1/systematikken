import { useState } from "react";
import { Navigate, useNavigate, useSearchParams } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import { api } from "../api";
import { useMe } from "../session";
import { Field, Loading, useFieldErrors, useTitle } from "../ui";
import logo from "../assets/logo.png";

const errorTexts: Record<string, string> = {
  afbrudt: "Login blev afbrudt. Prøv igen.",
  email: "Din konto gav os ikke en e-mailadresse, så vi kan ikke logge dig ind.",
  oprettelse: "Vi kunne ikke oprette din bruger. Prøv igen.",
};

export function Login() {
  useTitle("Log ind");
  const me = useMe();
  const [params] = useSearchParams();
  const returnUrl = params.get("returnUrl") ?? "/";
  const error = errorTexts[params.get("fejl") ?? ""];
  const [email, setEmail] = useState("");
  const errors = useFieldErrors();
  const qc = useQueryClient();
  const navigate = useNavigate();

  if (me.isPending) return <main className="wrap"><Loading /></main>;
  if (me.data?.signedIn) return <Navigate to={returnUrl} replace />;

  return (
    <main className="wrap">
      <div className="calm-page">
        <img className="login-logo brand-logo" src={logo} alt="Systematikken" />
        <div className="calm-body">
          <h1>Mindre papir. Mere tid til børnene.</h1>
          <p className="muted lead-s">
            {me.data?.demo ? "Dette er en demo med en opdigtet institution. Alt du gør, bliver nulstillet i nat." : "Log ind med den konto, du allerede har."}
          </p>
          {error && <p className="error">{error}</p>}
        </div>
        <div className="calm-actions">
          {me.data?.demo && (
            <>
              <button
                className="btn primary big"
                onClick={async () => {
                  try {
                    await api.post("/auth/demo");
                    await qc.invalidateQueries();
                    navigate("/", { replace: true });
                  } catch (err) {
                    errors.handle(err);
                  }
                }}
              >
                Prøv demoen
              </button>
              {errors.message && <p className="error">{errors.message}</p>}
            </>
          )}
          {me.data?.providers.length === 0 && !me.data.devLogin && !me.data.demo && <p className="error">Login er ikke sat op endnu.</p>}
          {me.data?.providers.map((p, i) => (
            <a key={p.name} className={`btn big ${i === 0 && !me.data?.demo ? "primary" : ""}`} href={`/auth/login/${p.name}?returnUrl=${encodeURIComponent(returnUrl)}`}>
              Fortsæt med {p.displayName}
            </a>
          ))}
          {!me.data?.demo && <p className="hint center">Gratis. Vi gemmer ingen adgangskoder.</p>}

          {me.data?.devLogin && (
            <form
              onSubmit={async (e) => {
                e.preventDefault();
                try {
                  await api.post("/auth/dev", { email });
                  await qc.invalidateQueries();
                  navigate(returnUrl, { replace: true });
                } catch (err) {
                  errors.handle(err);
                }
              }}
            >
              <Field label="Udviklerlogin (kun til test)" name="email" error={errors.errors.email}>
                <div className="inline">
                  <input id="email" type="email" required value={email} onChange={(e) => setEmail(e.target.value)} placeholder="navn@eksempel.dk" />
                  <button className="btn" type="submit">Log ind</button>
                </div>
              </Field>
            </form>
          )}
        </div>
      </div>
    </main>
  );
}
