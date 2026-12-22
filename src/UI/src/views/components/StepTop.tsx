import React, { useEffect, useRef } from 'react';

/** At the top of a wizard step: a new step starts at its top, not where the previous one was scrolled. */
export const StepTop: React.FC = () => {
    const ref = useRef<HTMLSpanElement>(null);
    useEffect(() => {
        for (let el = ref.current?.parentElement ?? null; el; el = el.parentElement) {
            if (el.scrollTop > 0) { el.scrollTop = 0; }
        }
    }, []);
    return <span ref={ref} />;
};
