import { useState } from "react";
import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { api } from "../api";
import { useMe } from "../session";
import { Failed, Loading, Puzzle, Tile, useTitle } from "../ui";

type Item = { id: string; title: string; detail: string; link: string; action: string; important: boolean };
type Billing = { month: string; missing: number; charges: number; amount: string };
type Todo = { items: Item[]; setup: Item[]; setupTotal: number; billing: Billing | null };

/** Which tile goes with which kind of item. Pink means "look here", sage means good news, butter means news. */
function tileFor(i: Item): Parameters<typeof Tile>[0] {
  if (i.id.startsWith("enrol-")) return { icon: "check", tone: "sage" };
  if (i.id.startsWith("payer-")) return { icon: "person", tone: "pink" };
  if (i.id.startsWith("subsidy-")) return { icon: "coin", tone: "pink" };
  if (i.id.startsWith("remind-")) return { icon: "clock", tone: "butter" };
  if (i.id.startsWith("import-")) return { icon: "upload", tone: "sage" };
  if (i.id === "owing") return { icon: "coin", tone: "pink" };
  if (i.id === "new") return { icon: "list", tone: "butter" };
  return { icon: "puzzle", tone: "sage" };
}

function greeting(now: Date) {
  const h = now.getHours();
  return h < 10 ? "Godmorgen" : h < 17 ? "Goddag" : "Godaften";
}

/**
 * The home screen shows one thing at a time: the next task large, the rest folded away.
 * The month's billing is shared by everyone, so it is a quiet status below, not a task.
 */
export function Todo() {
  useTitle("Opgaver");
  const me = useMe();
  const q = useQuery({ queryKey: ["todo"], queryFn: () => api.get<Todo>("/api/todo") });
  const [showRest, setShowRest] = useState(false);
  const [showSetup, setShowSetup] = useState(false);
  const now = new Date();
  const first = (me.data?.name ?? "").split(/[ @]/)[0];
  const firstName = first ? first[0].toUpperCase() + first.slice(1) : "";

  const items = q.data?.items ?? [];
  const setup = q.data?.setup ?? [];
  // With nothing else waiting, the next setup step becomes the next thing.
  const next = items[0] ?? setup[0];
  const rest = items.length > 0 ? items.slice(1) : [];
  const setupLeft = items.length > 0 ? setup : setup.slice(1);
  const setupTotal = q.data?.setupTotal ?? 6;

  return (
    <div className="home">
      <div className="greeting">
        <div>
          <p className="muted" style={{ margin: 0 }}>{now.toLocaleDateString("da-DK", { weekday: "long", day: "numeric", month: "long" }).replace(/^./, (c) => c.toUpperCase())}</p>
          <h1>{greeting(now)}{firstName && `, ${firstName}`}</h1>
        </div>
      </div>

      {q.isPending && <Loading />}
      {q.error && <Failed error={q.error} />}

      {q.data && !next && (
        <section className="next calm">
          <Puzzle size={52} />
          <div>
            <h2>Alt er på plads</h2>
            <p className="muted">Der er ikke noget, der venter på dig lige nu.</p>
          </div>
        </section>
      )}

      {next && (
        <section className="next" aria-labelledby="next-title">
          <span className="next-label">Det næste</span>
          <Tile {...tileFor(next)} />
          <h2 id="next-title">{next.title}</h2>
          <p className="muted">{next.detail}</p>
          <Link className="btn primary big" to={next.link}>{next.action}</Link>
        </section>
      )}

      {rest.length > 0 && (
        <section className="panel fold">
          <button className="fold-h" aria-expanded={showRest} onClick={() => setShowRest(!showRest)}>
            <span className="count ok">{rest.length}</span>
            <span className="grow">{rest.length === 1 ? "anden ting venter" : "andre ting venter"}</span>
            <Chevron open={showRest} />
          </button>
          {showRest && rest.map((i) => <Row key={i.id} item={i} />)}
        </section>
      )}

      {q.data?.billing && <BillingStatus b={q.data.billing} />}

      {setupLeft.length > 0 && (
        <section className="setup-line">
          <button className="fold-h plain" aria-expanded={showSetup} onClick={() => setShowSetup(!showSetup)}>
            <span className="bar" aria-hidden="true">
              <span style={{ width: `${((setupTotal - setup.length) / setupTotal) * 100}%` }} />
            </span>
            <span className="hint">Opsætning {setupTotal - setup.length} af {setupTotal}</span>
            <Chevron open={showSetup} />
          </button>
          {showSetup && <div className="panel">{setupLeft.map((i) => <Row key={i.id} item={i} />)}</div>}
        </section>
      )}
    </div>
  );
}

/** Who approves the month is up to the staff. The status says what has to be recorded first. */
function BillingStatus({ b }: { b: Billing }) {
  const ready = b.missing === 0;
  return (
    <Link className={`billing-status ${ready ? "ready" : ""}`} to="/opkraevning">
      <span className="billing-h">
        <span className="title">Opkrævning for {b.month}</span>
        <span className="billing-tag">Fælles</span>
      </span>
      <span>
        {ready
          ? `Klar: ${b.charges} opkrævninger på ${b.amount}. En af jer kan godkende den.`
          : `${b.missing} ting mangler, før den kan køre. Derefter kan en af jer godkende.`}
      </span>
    </Link>
  );
}

function Chevron({ open }: { open: boolean }) {
  return (
    <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" style={{ transform: open ? "rotate(90deg)" : undefined, flex: "none" }}>
      <path d="M9 6l6 6-6 6" />
    </svg>
  );
}

function Row({ item }: { item: Item }) {
  return (
    <div className={`row ${item.important ? "important" : ""}`}>
      <Tile {...tileFor(item)} />
      <div className="grow">
        <div className="title">{item.title}</div>
        <div className="hint">{item.detail}</div>
      </div>
      <Link className={`btn ${item.important ? "primary" : ""}`} to={item.link}>{item.action}</Link>
    </div>
  );
}
