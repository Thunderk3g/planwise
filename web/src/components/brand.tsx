import Image from "next/image";

import { cn } from "@/lib/utils";

/** "Built by Wisp-tech", with the builder's logo. `light` is for dark or blue backgrounds. */
export function BuiltBy({ light = false, className }: { light?: boolean; className?: string }) {
  return (
    <span
      className={cn("inline-flex items-center gap-2 text-xs", light ? "text-white/80" : "text-muted-foreground", className)}
    >
      <Image src="/brand/wisp-tech-logo.png" alt="Wisp-tech logo" width={24} height={24} unoptimized className="size-6 rounded-md" />
      <span>
        Built by <strong className="font-semibold">Wisp-tech</strong>
      </span>
    </span>
  );
}

/**
 * The picture on the sign-in screens: a small board, a timeline and a progress ring, drawn
 * in the app's blue so it needs no image file.
 */
export function PlanIllustration({ className }: { className?: string }) {
  const card = (x: number, y: number, w: number, accent: string) => (
    <g key={`${x}-${y}`}>
      <rect x={x} y={y} width={w} height="34" rx="6" fill="#fff" fillOpacity="0.95" />
      <rect x={x + 10} y={y + 10} width={w * 0.55} height="5" rx="2.5" fill="#09326c" fillOpacity="0.55" />
      <rect x={x + 10} y={y + 20} width="16" height="5" rx="2.5" fill={accent} />
      <circle cx={x + w - 13} cy={y + 22} r="6" fill="#85b8ff" />
    </g>
  );
  return (
    <svg viewBox="0 0 420 300" className={className} role="img" aria-label="A task board with columns, a timeline and a progress ring">
      {/* Board */}
      <rect x="10" y="10" width="290" height="190" rx="14" fill="#fff" fillOpacity="0.12" stroke="#fff" strokeOpacity="0.25" />
      {["To do", "In progress", "Done"].map((label, i) => (
        <g key={label}>
          <rect x={22 + i * 92} y="24" width="84" height="164" rx="9" fill="#fff" fillOpacity="0.1" />
          <text x={30 + i * 92} y="42" fill="#fff" fillOpacity="0.85" fontSize="10" fontWeight="600" fontFamily="system-ui, sans-serif">
            {label.toUpperCase()}
          </text>
        </g>
      ))}
      {card(28, 52, 72, "#f5cd47")}
      {card(28, 94, 72, "#e2483d")}
      {card(120, 52, 72, "#4bae6c")}
      {card(212, 52, 72, "#4bae6c")}
      {card(212, 94, 72, "#8270db")}
      {card(212, 136, 72, "#4bae6c")}
      {/* Timeline */}
      <rect x="40" y="220" width="370" height="70" rx="14" fill="#fff" fillOpacity="0.12" stroke="#fff" strokeOpacity="0.25" />
      <rect x="56" y="236" width="150" height="12" rx="6" fill="#85b8ff" />
      <rect x="150" y="256" width="170" height="12" rx="6" fill="#fff" fillOpacity="0.9" />
      <rect x="290" y="274" width="100" height="8" rx="4" fill="#f5cd47" fillOpacity="0.9" />
      <path d="M206 242h18v20" fill="none" stroke="#fff" strokeOpacity="0.7" strokeWidth="2" strokeLinecap="round" />
      {/* Progress ring */}
      <circle cx="362" cy="120" r="44" fill="#fff" fillOpacity="0.12" />
      <circle cx="362" cy="120" r="32" fill="none" stroke="#fff" strokeOpacity="0.25" strokeWidth="10" />
      <circle
        cx="362"
        cy="120"
        r="32"
        fill="none"
        stroke="#fff"
        strokeWidth="10"
        strokeLinecap="round"
        strokeDasharray={`${2 * Math.PI * 32 * 0.72} ${2 * Math.PI * 32}`}
        transform="rotate(-90 362 120)"
      />
      <text x="362" y="125" textAnchor="middle" fill="#fff" fontSize="15" fontWeight="700" fontFamily="system-ui, sans-serif">
        72%
      </text>
    </svg>
  );
}
