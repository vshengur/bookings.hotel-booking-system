import { useEffect, useRef, useState } from 'react';
import { GatewayError, roomOrderConsent, type RoomOrderDecision } from './api/gateway';

// Never persist the decision locally. Other tabs only receive an invalidation.
export function useRoomOrder(owner?: string) {
  const [decision, setDecision] = useState<{ owner: string; choice: RoomOrderDecision }>();
  const choice = decision?.owner === owner ? decision?.choice : undefined;
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const channel = useRef<BroadcastChannel | null>(null);
  const pending = useRef<AbortController | null>(null);
  const reload = () => setAttempt(n => n + 1);

  useEffect(() => {
    if (!owner) return;
    const updates = typeof BroadcastChannel === 'function' ? new BroadcastChannel('room-order') : null;
    channel.current = updates;
    function refresh() {
      if (pending.current) return;
      setDecision(undefined);
      reload();
    }
    updates?.addEventListener('message', refresh);
    window.addEventListener('focus', refresh);
    return () => {
      updates?.close();
      window.removeEventListener('focus', refresh);
      pending.current?.abort();
    };
  }, [owner]);

  useEffect(() => {
    if (!owner) return;
    const controller = new AbortController();
    roomOrderConsent(owner, controller.signal).then(result => {
      if (controller.signal.aborted) return;
      setDecision({ owner, choice: result });
      setError('');
    }).catch(() => {
      if (controller.signal.aborted) return;
      setDecision(undefined);
      setError('We couldn’t check your choice. Rooms will appear in the usual order.');
    });
    return () => controller.abort();
  }, [owner, attempt]);

  async function toggle() {
    if (!owner || !choice || pending.current) return;
    const controller = new AbortController();
    pending.current = controller;
    setSaving(true);
    try {
      const next = await roomOrderConsent(owner, controller.signal, { revision: choice.revision, granted: !choice.granted });
      if (controller.signal.aborted) return;
      setDecision({ owner, choice: next });
      channel.current?.postMessage('refresh');
    } catch (e) {
      if (controller.signal.aborted) return;
      setDecision(undefined);
      setError(e instanceof GatewayError && e.status === 409
        ? 'Your choice changed elsewhere. Reload it before making another change.'
        : 'We couldn’t confirm your change. Reload to check your current choice.');
    } finally {
      pending.current = null;
      setSaving(false);
    }
  }

  return { choice, saving, toggle, error, reload };
}
