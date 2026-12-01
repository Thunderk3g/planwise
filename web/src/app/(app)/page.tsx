"use client";

import { useRouter } from "next/navigation";
import { useEffect } from "react";

import { Loading } from "@/components/page";

export default function Home() {
  const router = useRouter();
  useEffect(() => router.replace("/projects"), [router]);
  return <Loading />;
}
