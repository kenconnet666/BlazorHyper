const sessions = new Map();
const sessionQueues = new Map();

function selector(sessionId, nodeId) {
  return `[data-zui-session="${CSS.escape(sessionId)}"][data-zui-behavior-node="${CSS.escape(nodeId)}"]`;
}

function serializeOptions(value) {
  return JSON.stringify(value ?? {});
}

async function disposeAttachment(attachment) {
  try {
    await attachment.handle?.dispose?.();
  } catch (error) {
    console.error("Zui behavior dispose failed", attachment.id, error);
  }
}

async function disposeState(state) {
  for (const attachments of state.nodes.values()) {
    for (const attachment of [...attachments.values()].reverse()) await disposeAttachment(attachment);
  }
  state.nodes.clear();
}

async function synchronize(sessionId, snapshots) {
  let state = sessions.get(sessionId);
  if (!state) {
    state = { nodes: new Map() };
    sessions.set(sessionId, state);
  }

  const nextNodeIds = new Set(snapshots.map(node => node.nodeId));
  for (const [nodeId, attachments] of [...state.nodes]) {
    if (nextNodeIds.has(nodeId)) continue;
    for (const attachment of [...attachments.values()].reverse()) await disposeAttachment(attachment);
    state.nodes.delete(nodeId);
  }

  for (const snapshot of snapshots) {
    const element = document.querySelector(selector(sessionId, snapshot.nodeId));
    let current = state.nodes.get(snapshot.nodeId);
    if (!current) {
      current = new Map();
      state.nodes.set(snapshot.nodeId, current);
    }

    const nextIds = new Set(snapshot.behaviors.map(behavior => behavior.id));
    for (const [id, attachment] of [...current]) {
      if (nextIds.has(id) && attachment.element === element) continue;
      await disposeAttachment(attachment);
      current.delete(id);
    }
    if (!element) continue;

    for (const behavior of snapshot.behaviors) {
      const optionsJson = serializeOptions(behavior.options);
      const existing = current.get(behavior.id);
      if (existing && existing.revision === behavior.revision &&
          existing.modulePath === behavior.modulePath && existing.exportName === behavior.exportName) {
        if (existing.optionsJson !== optionsJson) {
          await existing.handle?.update?.(behavior.options ?? {});
          existing.optionsJson = optionsJson;
        }
        continue;
      }
      if (existing) await disposeAttachment(existing);

      const module = await import(behavior.modulePath);
      const implementation = module[behavior.exportName];
      if (!implementation || typeof implementation.mount !== "function") {
        throw new Error(`Behavior '${behavior.id}' has no mount export '${behavior.exportName}'.`);
      }
      const handle = await implementation.mount(element, behavior.options ?? {});
      current.set(behavior.id, {
        id: behavior.id,
        element,
        revision: behavior.revision,
        modulePath: behavior.modulePath,
        exportName: behavior.exportName,
        optionsJson,
        handle
      });
    }
  }
}

function enqueue(sessionId, work) {
  const previous = sessionQueues.get(sessionId) ?? Promise.resolve();
  const next = previous.then(work, work).finally(() => {
    if (sessionQueues.get(sessionId) === next) sessionQueues.delete(sessionId);
  });
  sessionQueues.set(sessionId, next);
  return next;
}

export function syncBehaviors(sessionId, snapshots) {
  return enqueue(sessionId, () => synchronize(sessionId, snapshots));
}

export function disposeBehaviorSession(sessionId) {
  return enqueue(sessionId, async () => {
    const state = sessions.get(sessionId);
    if (!state) return;
    sessions.delete(sessionId);
    await disposeState(state);
  });
}

function focusableElements(root) {
  return [...root.querySelectorAll(
    'a[href],button:not([disabled]),input:not([disabled]),select:not([disabled]),textarea:not([disabled]),[tabindex]:not([tabindex="-1"])')]
    .filter(element => !element.hidden && element.getAttribute("aria-hidden") !== "true");
}

export const autoFocus = {
  mount(element, options) {
    let disposed = false;
    requestAnimationFrame(() => requestAnimationFrame(() => {
      if (disposed || !element.isConnected) return;
      element.focus({ preventScroll: options.preventScroll === true });
      if (options.selectAll === true && typeof element.select === "function") element.select();
    }));
    return { dispose() { disposed = true; } };
  }
};

export const focusTrap = {
  mount(element, options) {
    const previous = document.activeElement;
    const initial = options.initialFocusSelector
      ? element.querySelector(options.initialFocusSelector)
      : focusableElements(element)[0];
    queueMicrotask(() => initial?.focus());
    const onKeyDown = event => {
      if (event.key !== "Tab") return;
      const items = focusableElements(element);
      if (items.length === 0) {
        event.preventDefault();
        element.focus();
        return;
      }
      const first = items[0];
      const last = items[items.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };
    element.addEventListener("keydown", onKeyDown);
    return {
      update(next) { options = next; },
      dispose() {
        element.removeEventListener("keydown", onKeyDown);
        if (options.restoreFocus !== false && previous?.isConnected) previous.focus();
      }
    };
  }
};

export const escapeKey = {
  mount(element, options) {
    const onKeyDown = event => {
      if (event.key !== "Escape") return;
      if (options.preventDefault !== false) event.preventDefault();
      if (options.stopPropagation !== false) event.stopPropagation();
      element.dispatchEvent(new CustomEvent(options.eventName || "zui:dismiss", {
        bubbles: true,
        composed: true
      }));
    };
    element.addEventListener("keydown", onKeyDown);
    return {
      update(next) { options = next; },
      dispose() { element.removeEventListener("keydown", onKeyDown); }
    };
  }
};

export const portal = {
  mount(element, options) {
    const isDialog = element instanceof HTMLDialogElement;
    if (isDialog) {
      if (!element.isConnected) return { dispose() {} };
      if (element.open) element.close();
      if (options.modal !== false) element.showModal();
      else element.show();
    } else {
      if (!element.isConnected) return { dispose() {} };
      element.setAttribute("popover", "manual");
      element.showPopover();
    }
    return {
      update(next) {
        if (!isDialog || next.modal === options.modal) {
          options = next;
          return;
        }
        if (element.open) element.close();
        if (next.modal !== false) element.showModal();
        else element.show();
        options = next;
      },
      dispose() {
        if (!element.isConnected) return;
        if (isDialog && element.open) element.close();
        else if (!isDialog && element.matches(":popover-open")) element.hidePopover();
      }
    };
  }
};
