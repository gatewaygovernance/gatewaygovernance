// Gate simulator: `stop` is the index of the gate that refuses the call; reasons are the gateway's own codes.
const CALLS = {
  ok: { stop: null, reason: "none", story: "An agent looks up an order for a signed-in person. The tool is in its contract, so every gate opens." },
  token: { stop: 0, reason: "token_invalid", story: "The caller signs its own token. The signature does not match a trusted issuer, so the call ends at the first gate." },
  grant: { stop: 1, reason: "not_granted", story: "A real agent asks for a refund tool that is not in its contract. Being authenticated is not enough." },
  write: { stop: 2, reason: "human_approval_required", story: "A high-tier agent tries to change a record on its own. The person it acts for has not approved the write." },
  manifest: { stop: 5, reason: "manifest_mismatch", story: "The server changed the tool's description after approval. The tool is refused, then withdrawn for every agent." },
  inject: { stop: 6, reason: "inspection_blocked", story: "The tool's reply hides instructions for the agent. With injection set to block, the agent never sees it." },
};

const gates = [...document.querySelectorAll("#gates li")];
const buttons = [...document.querySelectorAll("[data-call]")];
const token = document.getElementById("call");
const text = (id, value) => { document.getElementById(id).textContent = value; };
const still = matchMedia("(prefers-reduced-motion: reduce)");
let timer;

/** Moves the call to a gate; an index past the last gate parks it at the end of the road. */
function moveTo(index) {
  const track = document.getElementById("gates").clientWidth;
  const position = (index / gates.length) * track - token.offsetWidth - 6;
  const end = track - token.offsetWidth;
  token.style.transform = `translateX(${Math.max(0, Math.min(index >= gates.length ? end : position, end))}px)`;
}

/** Shows the final verdict of a call. */
function finish({ stop, reason, story }) {
  token.classList.toggle("refused", stop !== null);
  text("decision", stop === null ? "allow" : "deny");
  text("reason", reason);
  text("story", story);
}

/** Sends one call through the gates, a gate at a time. */
function send(name) {
  clearTimeout(timer);
  const call = CALLS[name];
  const last = call.stop ?? gates.length;
  buttons.forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.call === name)));
  gates.forEach((g) => { g.className = "idle"; });
  token.classList.remove("refused");
  moveTo(0);

  const step = (i) => {
    moveTo(i);
    if (i < last) {
      gates[i].className = "open";
      timer = setTimeout(step, still.matches ? 0 : 340, i + 1);
      return;
    }
    if (call.stop !== null) gates[i].className = "shut";
    finish(call);
  };
  step(0);
}

buttons.forEach((b) => b.addEventListener("click", () => send(b.dataset.call)));
addEventListener("resize", () => {
  const shut = gates.findIndex((g) => g.className === "shut");
  moveTo(shut < 0 ? gates.length : shut);
});
send("ok");

// Control search
const query = document.getElementById("q");
const controls = [...document.querySelectorAll(".cat li")];

const details = controls.map((item) => item.querySelector("details"));
const all = document.getElementById("all");

/** Opens or closes every control. */
function openAll(open) {
  details.forEach((d) => { d.open = open; });
  all.setAttribute("aria-pressed", String(open));
  text("all", open ? "Close all" : "Open all");
}
all.addEventListener("click", () => openAll(all.getAttribute("aria-pressed") !== "true"));

/** Hides controls, and then categories, that do not contain every word searched for. Opens a match only its details explain. */
function filter() {
  openAll(false);
  const words = query.value.toLowerCase().split(/\s+/).filter(Boolean);
  let shown = 0;
  for (const item of controls) {
    const category = item.closest(".cat").querySelector("h3").textContent;
    const finds = (element) => words.every((w) => `${element.textContent} ${category}`.toLowerCase().includes(w));
    item.hidden = !finds(item);
    item.querySelector("details").open = !item.hidden && !finds(item.querySelector("summary"));
    if (!item.hidden) shown += 1;
  }
  document.querySelectorAll(".cat").forEach((cat) => { cat.hidden = !cat.querySelector("li:not([hidden])"); });
  document.getElementById("none").hidden = shown > 0;
  text("count", words.length ? `${shown} of ${controls.length} shown` : `${controls.length} listed`);
}
query.addEventListener("input", filter);
filter();
