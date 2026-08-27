const checkpointKey = "blazorhyper:host-restart:v1";
const maximumRetryCount = 20;

function captureCheckpoint() {
  const active = document.activeElement;
  const checkpoint = {
    version: 1,
    capturedAt: Date.now(),
    location: location.pathname + location.search + location.hash,
    scrollX: window.scrollX,
    scrollY: window.scrollY,
    focusId: active instanceof HTMLElement && active.id ? active.id : null
  };
  sessionStorage.setItem(checkpointKey, JSON.stringify(checkpoint));
}

function restoreCheckpoint() {
  const serialized = sessionStorage.getItem(checkpointKey);
  if (!serialized) {
    return;
  }

  sessionStorage.removeItem(checkpointKey);
  try {
    const checkpoint = JSON.parse(serialized);
    const current = location.pathname + location.search + location.hash;
    if (checkpoint.version !== 1 ||
        checkpoint.location !== current ||
        Date.now() - checkpoint.capturedAt > 5 * 60 * 1000) {
      return;
    }

    // Router FocusOnNavigate runs after the circuit starts. Restore the explicit
    // pre-restart target afterwards so router focus doesn't win the race.
    setTimeout(() => requestAnimationFrame(() => {
      window.scrollTo(checkpoint.scrollX ?? 0, checkpoint.scrollY ?? 0);
      if (checkpoint.focusId) {
        document.getElementById(checkpoint.focusId)?.focus({ preventScroll: true });
      }
    }), 500);
  } catch {
    // A malformed development checkpoint is disposable and must never block startup.
  }
}

function retryDelay(attempt) {
  return Math.min(250 * 2 ** attempt, 2000);
}

let currentReconnection = null;

function startReconnection() {
  captureCheckpoint();
  let canceled = false;

  const run = (async () => {
    for (let attempt = 0; attempt < maximumRetryCount; attempt++) {
      await new Promise(resolve => setTimeout(resolve, retryDelay(attempt)));
      if (canceled) {
        return;
      }

      try {
        const reconnected = await Blazor.reconnect();
        if (!reconnected) {
          location.reload();
          return;
        }

        return;
      } catch {
        // The host is still unavailable. Continue within the bounded retry window.
      }
    }

    location.reload();
  })();

  return {
    cancel() {
      canceled = true;
    },
    run
  };
}

window.addEventListener("beforeunload", captureCheckpoint);

await Blazor.start({
  circuit: {
    reconnectionHandler: {
      onConnectionDown() {
        currentReconnection ??= startReconnection();
      },
      onConnectionUp() {
        currentReconnection?.cancel();
        currentReconnection = null;
      }
    }
  }
});

restoreCheckpoint();
