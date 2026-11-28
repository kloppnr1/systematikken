import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import { api } from "../api";
import { fmtKr } from "../format";
import { Panel, Pill, useFieldErrors, useTitle, useToast } from "../ui";

type Candidate = { id: string; name: string };
type Line = {
  line: number; label: string; childId: string | null; candidates: Candidate[];
  status: "match" | "choose" | "unknown" | "notStarted" | "left"; note: string | null;
  freePlace: number; siblingDiscount: number; currentFreePlace: number | null; currentSiblingDiscount: number | null;
  changed: boolean; correction: number; selected: boolean;
};
type Preview = { month: string; monthName: string; lines: Line[]; notInFile: string[] };
type Choice = { childId: string | null; selected: boolean };

const statusText: Record<Line["status"], [string, string]> = {
  match: ["Fundet", "good"],
  choose: ["Vælg barn", "warn"],
  unknown: ["Ukendt barn", "bad"],
  notStarted: ["Ikke startet", ""],
  left: ["Stoppet", ""],
};

/**
 * The municipality's subsidy list. The file is read on the server and thrown away; CPR numbers never reach this page.
 * The manager sees each child with the new and the current amounts, picks a child where two fit, and saves.
 */
export function SubsidyFile() {
  useTitle("Indlæs tilskudsfil");
  const [preview, setPreview] = useState<Preview | null>(null);
  const [choices, setChoices] = useState<Choice[]>([]);
  const [busy, setBusy] = useState(false);
  const errors = useFieldErrors();
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();

  const chosen = preview ? preview.lines.map((l, i) => ({ l, c: choices[i] })).filter(({ c }) => c.selected && c.childId) : [];
  const unchanged = preview ? preview.lines.filter((l) => l.status === "match" && !l.changed && l.correction === 0).length : 0;

  const save = async () => {
    setBusy(true);
    try {
      await api.post("/api/billing/subsidy-file/apply", {
        lines: chosen.map(({ l, c }) => ({ childId: c.childId, freePlace: l.freePlace, siblingDiscount: l.siblingDiscount, correction: l.correction })),
      });
      await qc.invalidateQueries();
      toast(`Tilskud for ${chosen.length} ${chosen.length === 1 ? "barn" : "børn"} er gemt`);
      navigate("/opkraevning");
    } catch (err) {
      errors.handle(err);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="narrow">
      <Link className="back" to="/opkraevning">← Opkrævning</Link>
      <h1>Indlæs tilskudsfil</h1>

      {!preview && (
        <Panel title="Tilskudsliste fra kommunen">
          <form
            className="panel-b"
            onSubmit={async (e) => {
              e.preventDefault();
              errors.clear();
              setBusy(true);
              try {
                const p = await api.post<Preview>("/api/billing/subsidy-file", new FormData(e.currentTarget));
                setPreview(p);
                setChoices(p.lines.map((l) => ({ childId: l.childId, selected: l.selected })));
              } catch (err) {
                errors.handle(err);
              } finally {
                setBusy(false);
              }
            }}
          >
            <p>Læg kommunens liste over friplads og søskendetilskud ind, som Excel, CSV eller PDF. Du ser listen, før noget bliver gemt.</p>
            <input type="file" name="file" required accept=".xlsx,.csv,.txt,.pdf" aria-label="Tilskudsfil" />
            {(errors.errors.file || errors.message) && <p className="error">{errors.errors.file ?? errors.message}</p>}
            <p className="hint">Vi gemmer ikke filen og ingen CPR-numre. Børnene findes ud fra fødselsdato og navn.</p>
            <p><button className="btn primary" type="submit" disabled={busy}>{busy ? "Læser filen…" : "Vis indholdet"}</button></p>
          </form>
        </Panel>
      )}

      {preview && (
        <>
          <p className="muted">
            Tilskuddene gælder fra {preview.monthName}. {unchanged > 0 && `${unchanged} ${unchanged === 1 ? "barn har" : "børn har"} samme tilskud som nu og er ikke valgt.`}
          </p>
          <Panel title="Børn i filen" aside={<span className="count">{preview.lines.length}</span>}>
            {preview.lines.map((l, i) => (
              <PreviewRow
                key={i}
                line={l}
                choice={choices[i]}
                onChange={(c) => setChoices(choices.map((x, j) => (j === i ? c : x)))}
              />
            ))}
          </Panel>

          {preview.notInFile.length > 0 && (
            <Panel title="Har tilskud nu, men står ikke i filen">
              <div className="panel-b">
                <p className="hint">De bliver ikke ændret. Tjek med kommunen, om tilskuddet er stoppet.</p>
                <p>{preview.notInFile.join(", ")}</p>
              </div>
            </Panel>
          )}

          {errors.message && <p className="error">{errors.message}</p>}
          <div className="inline">
            <button className="btn primary" disabled={busy || chosen.length === 0} onClick={save}>
              {busy ? "Gemmer…" : `Gem tilskud for ${chosen.length} ${chosen.length === 1 ? "barn" : "børn"}`}
            </button>
            <button className="btn link" onClick={() => { setPreview(null); errors.clear(); }}>Vælg en anden fil</button>
          </div>
        </>
      )}
    </div>
  );
}

function PreviewRow({ line: l, choice, onChange }: { line: Line; choice: Choice; onChange: (c: Choice) => void }) {
  const [text, tone] = statusText[l.status];
  const canSave = !!choice.childId;
  const id = `line-${l.line}`;
  return (
    <div className={`row ${l.status === "unknown" ? "bad" : l.status === "choose" && !choice.childId ? "warn" : ""}`}>
      <input
        id={id}
        type="checkbox"
        checked={choice.selected && canSave}
        disabled={!canSave}
        onChange={(e) => onChange({ ...choice, selected: e.target.checked })}
        aria-label={`Gem tilskud for ${l.label}`}
      />
      <div className="grow">
        <label htmlFor={id} className="title" style={{ margin: 0 }}>{l.label}</label>
        <div className="hint">
          Friplads {fmtKr(l.freePlace)}<Before now={l.currentFreePlace} next={l.freePlace} show={l.status === "match"} />
          {" · "}søskende {fmtKr(l.siblingDiscount)}<Before now={l.currentSiblingDiscount} next={l.siblingDiscount} show={l.status === "match"} />
          {l.status === "match" && !l.changed && " · som nu"}
        </div>
        {l.correction !== 0 && (
          <div className="hint">
            Regulering for tidligere måneder: {l.correction > 0 ? `forældrene betaler ${fmtKr(l.correction)} mere` : `forældrene får ${fmtKr(-l.correction)} retur`}
          </div>
        )}
        {l.note && <div className="hint">{l.note}</div>}
        {l.status === "unknown" && <div className="hint">Linje {l.line} i filen. Findes barnet ikke i Systematikken, så opret det først.</div>}
        {l.status === "choose" && (
          <select
            value={choice.childId ?? ""}
            onChange={(e) => onChange({ childId: e.target.value || null, selected: !!e.target.value })}
            aria-label={`Hvilket barn er ${l.label}?`}
            style={{ marginTop: ".4rem" }}
          >
            <option value="">Vælg barn</option>
            {l.candidates.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        )}
      </div>
      <Pill tone={tone}>{text}</Pill>
    </div>
  );
}

/** "(før 1.240,00 kr.)" after an amount that changes. */
function Before({ now, next, show }: { now: number | null; next: number; show: boolean }) {
  if (!show || (now ?? 0) === next) return null;
  return <> (før {fmtKr(now ?? 0)})</>;
}
