const strictSessions = new Map();

function getStrictSession(sessionId) {
  let state = strictSessions.get(sessionId);
  if (state) return state;

  if (typeof CSSStyleSheet !== "function" || !("adoptedStyleSheets" in document)) {
    throw new Error("Strict Zui runtime CSS requires constructable stylesheets.");
  }
  const sheet = new CSSStyleSheet();
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
  state = { sheet, nodes: new Map() };
  strictSessions.set(sessionId, state);
  return state;
}

function nodeSelector(sessionId, nodeId) {
  return `[data-zui-session="${CSS.escape(sessionId)}"][data-zui-style="${CSS.escape(nodeId)}"]`;
}

export function applyVariables(sessionId, nodeId, variables, mode) {
  if (mode === "strict") {
    const state = getStrictSession(sessionId);
    if (Object.keys(variables).length === 0) state.nodes.delete(nodeId);
    else state.nodes.set(nodeId, variables);
    const rules = [];
    for (const [id, values] of state.nodes) {
      const declarations = Object.entries(values)
        .map(([name, value]) => `${name}:${value};`)
        .join("");
      rules.push(`${nodeSelector(sessionId, id)}{${declarations}}`);
    }
    state.sheet.replaceSync(rules.join(""));
    return;
  }

  const element = document.querySelector(nodeSelector(sessionId, nodeId));
  if (!element) return;
  if (Object.keys(variables).length === 0) {
    for (const name of [...element.style]) {
      if (name.startsWith("--z-")) element.style.removeProperty(name);
    }
    return;
  }
  for (const [name, value] of Object.entries(variables)) {
    element.style.setProperty(name, value);
  }
}
