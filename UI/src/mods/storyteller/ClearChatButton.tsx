import { useEffect, useRef, useState } from "react";
import styles from "./storyteller.module.scss";
import { clearMessages } from "./bindings";

// Clearing also resets the conversation and can't be undone, so it takes two
// presses. The second is ignored for a moment so a double-click doesn't count
// as both.
export const CLEAR_ARM_DELAY_MS = 500;
const CLEAR_DISARM_MS = 4000;

export function ClearChatButton({ disabled }: { disabled: boolean }) {
  const [armed, setArmed] = useState(false);
  const armedAt = useRef(0);

  useEffect(() => {
    if (disabled) setArmed(false);
  }, [disabled]);

  useEffect(() => {
    if (!armed) return;
    const t = setTimeout(() => setArmed(false), CLEAR_DISARM_MS);
    return () => clearTimeout(t);
  }, [armed]);

  const onClick = () => {
    if (!armed) {
      armedAt.current = Date.now();
      setArmed(true);
      return;
    }
    if (Date.now() - armedAt.current < CLEAR_ARM_DELAY_MS) return;
    setArmed(false);
    clearMessages();
  };

  return (
    <button
      type="button"
      className={`${styles.clear} ${armed && !disabled ? styles.clearArmed : ""}`}
      disabled={disabled}
      onClick={onClick}
    >
      {armed && !disabled ? "Click again to clear" : "Clear chat"}
    </button>
  );
}
