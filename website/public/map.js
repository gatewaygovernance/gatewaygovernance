// Stack map: where each control lives, from the `data-in` of its row in the list, and the order the controls run in.
// Steps follow the gateways' StageOrder; `at` names the parts that act in a step.
const START = { at: "agent", name: "The agent calls", controls: ["two-identities-per-call"] };
const END = { at: "audit", name: "The decision is recorded", controls: ["fail-closed-audit", "content-free-records"] };
const ROUTES = {
  tool: {
    title: "A tool call, step by step",
    about: "A refusal at any step ends the call there. It is recorded too.",
    steps: [
      START,
      { at: "mcp", name: "Is the caller genuine?", controls: ["token-scopes", "clean-token-claims", "replay-protection"] },
      { at: "mcp registry", name: "What does policy require?", controls: ["session-limits-by-risk", "persona-assurance", "no-regulated-data-in-test"] },
      { at: "mcp", name: "Is this call allowed?", controls: ["default-deny", "approval-for-writes", "rate-ceilings"] },
      { at: "mcp", name: "Is it the approved tool?", controls: ["schema-validation", "manifest-pinning"] },
      { at: "servers", name: "The tool runs", controls: ["mutual-tls-to-servers"] },
      { at: "mcp guardrail", name: "Is the result safe?", controls: ["tool-result-inspection"] },
      END,
    ],
  },
  model: {
    title: "A model call, step by step",
    about: "A refusal at any step ends the call there. It is recorded too.",
    steps: [
      START,
      { at: "llm", name: "Is the caller genuine?", controls: ["token-scopes", "clean-token-claims", "replay-protection"] },
      { at: "llm registry", name: "What does policy require?", controls: ["session-limits-by-risk", "persona-assurance", "workload-identity"] },
      { at: "llm", name: "Is this model allowed?", controls: ["model-allowlist", "no-provider-side-tools", "inspectable-content-only"] },
      { at: "llm", name: "Is there room left?", controls: ["rate-ceilings", "budgets"] },
      { at: "llm guardrail", name: "Is the prompt safe?", controls: ["prompt-inspection", "data-must-fit-the-model", "no-regulated-data-in-test"] },
      { at: "models llm guardrail", name: "Is the answer safe?", controls: ["completion-inspection", "content-safety"] },
      END,
    ],
  },
};

const parts = [...document.querySelectorAll("[data-part]")];
const routes = [...document.querySelectorAll("[data-route]")];
const list = document.getElementById("placed-list");
const livesIn = (part) => controls.filter((item) => item.dataset.in.split(" ").includes(part));
const partName = (key) => parts.find((p) => p.dataset.part === key).querySelector("b").textContent;
let walk;

/** Creates an element holding text. */
function make(tag, content) {
  const element = document.createElement(tag);
  element.textContent = content;
  return element;
}

/** A link to a control's row in the list below. */
function linkTo(item) {
  const link = make("a", item.querySelector("summary b").textContent);
  link.href = `#${item.id}`;
  return link;
}

/** Shows a title, a sentence and a list, and marks the button they came from. */
function show(button, title, about, items, flat) {
  clearTimeout(walk);
  parts.forEach((p) => { p.classList.remove("on"); p.setAttribute("aria-pressed", String(p === button)); });
  routes.forEach((r) => r.setAttribute("aria-pressed", String(r === button)));
  text("placed-title", title);
  text("placed-about", about);
  list.classList.toggle("flat", flat);
  list.replaceChildren(...items);
}

/** Brings the list up when a choice left it below the screen, as on a phone. */
function reveal() {
  const placed = document.getElementById("placed");
  if (placed.getBoundingClientRect().top > innerHeight - 160) placed.scrollIntoView();
}

/** Lists the controls that live in a part. */
function showPart(button) {
  const found = livesIn(button.dataset.part);
  const items = found.map((item) => { const li = make("li", ""); li.append(linkTo(item)); return li; });
  show(button, partName(button.dataset.part), button.dataset.about, items, true);
}

/** Lists a call's steps, then lights them and the parts they pass through one at a time. */
function showRoute(button, animate) {
  const { title, about, steps } = ROUTES[button.dataset.route];
  const items = steps.map((step, i) => {
    const li = make("li", "");
    li.append(make("b", `${i + 1}. ${step.name}`), make("span", step.at.split(" ").map(partName).join(" + ")));
    li.append(...step.controls.map((id) => linkTo(document.getElementById(id))));
    return li;
  });
  show(button, title, about, items, false);

  const light = (i) => {
    if (i === steps.length) return;
    items[i].classList.add("on");
    parts.filter((p) => steps[i].at.split(" ").includes(p.dataset.part)).forEach((p) => p.classList.add("on"));
    if (animate && !still.matches) walk = setTimeout(light, 420, i + 1);
    else light(i + 1);
  };
  light(0);
}

/** Opens the control the address points to, clearing a search that would hide it. */
function openTarget(id) {
  const item = controls.find((c) => c.id === id);
  if (!item) return;
  if (item.hidden) { query.value = ""; filter(); }
  item.querySelector("details").open = true;
  item.scrollIntoView();
}

parts.forEach((button) => {
  const count = livesIn(button.dataset.part).length;
  const label = make("span", count === 1 ? "1 control" : count ? `${count} controls` : "Outside the stack");
  label.className = "n";
  button.append(label);
  button.addEventListener("click", () => { showPart(button); reveal(); });
});
routes.forEach((button) => button.addEventListener("click", () => { showRoute(button, true); reveal(); }));
list.addEventListener("click", (event) => {
  const link = event.target.closest("a");
  if (link) openTarget(link.hash.slice(1));
});
addEventListener("hashchange", () => openTarget(location.hash.slice(1)));

document.getElementById("placed").classList.add("ready");
showRoute(routes[0], false);
openTarget(location.hash.slice(1));
