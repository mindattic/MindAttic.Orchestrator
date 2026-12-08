import type { TicketNode, TicketTreeNode } from "./ticketNodes";

/** A box's place in the map, in the map's own pixels. */
export interface MapRect {
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly h: number;
}

/** One drawn box: a repo or a ticket, at its depth under the map's root, its parent's key and its place. */
export interface MapBox extends MapRect {
  readonly key: string;
  readonly parentKey: string | null;
  readonly depth: number;
  readonly label: string;
  /** Null for a repo. */
  readonly node: TicketTreeNode | null;
  /** Whether it has children drawn inside it. */
  readonly container: boolean;
}

/** What a box's area stands for: the leaves under it, or its estimate in tokens. */
export type MapSize = "leaves" | "estimate";

/** The room a box keeps for its title over its children, the gap around them, and the smallest box drawn. */
export const MAP_HEADER = 18;
export const MAP_PAD = 3;
export const MAP_MIN = 6;

/** Each node's weight: its loaded children's sum, else its leaves (at least one) or estimate (a missing one the known mean). */
export function mapWeights(roots: readonly TicketNode[], size: MapSize): Map<string, number> {
  const known: number[] = [];
  const collect = (node: TicketNode) => {
    if (node.data?.kind === "ticket" && node.data.node.estimate !== null && node.data.node.estimate > 0)
      known.push(node.data.node.estimate);
    node.children?.forEach(collect);
  };
  roots.forEach(collect);
  const mean = known.length > 0 ? known.reduce((a, b) => a + b, 0) / known.length : 1;
  const weights = new Map<string, number>();
  const weigh = (node: TicketNode): number => {
    const kids = node.children ?? [];
    let weight = kids.reduce((sum, kid) => sum + weigh(kid), 0);
    if (weight === 0) {
      const leaves = node.data?.kind === "repo" ? node.data.repo.leaves : (node.data?.node.leaves ?? 0);
      const estimate = node.data?.kind === "ticket" ? node.data.node.estimate : null;
      weight =
        size === "leaves"
          ? Math.max(1, leaves)
          : estimate !== null && estimate > 0
            ? estimate
            : mean * Math.max(1, leaves);
    }
    weights.set(node.key, weight);
    return weight;
  };
  roots.forEach(weigh);
  return weights;
}

const worst = (row: readonly number[], side: number): number => {
  const sum = row.reduce((a, b) => a + b, 0);
  const max = Math.max(...row);
  const min = Math.min(...row);
  return Math.max((side * side * max) / (sum * sum), (sum * sum) / (side * side * min));
};

/** Squarified treemap: `weights` (in order) laid out in `rect`, each the share of its area its weight is of the total. */
export function squarify(weights: readonly number[], rect: MapRect): MapRect[] {
  const total = weights.reduce((a, b) => a + b, 0);
  if (weights.length === 0 || total <= 0 || rect.w <= 0 || rect.h <= 0)
    return weights.map(() => ({ x: rect.x, y: rect.y, w: 0, h: 0 }));
  const scale = (rect.w * rect.h) / total;
  const areas = weights.map((weight) => weight * scale);
  const out: MapRect[] = [];
  let { x, y, w, h } = rect;
  let index = 0;
  while (index < areas.length) {
    const side = Math.min(w, h);
    const row = [areas[index] ?? 0];
    while (index + row.length < areas.length) {
      const next = [...row, areas[index + row.length] ?? 0];
      if (worst(next, side) > worst(row, side)) break;
      row.push(next[next.length - 1] ?? 0);
    }
    const sum = row.reduce((a, b) => a + b, 0);
    const last = index + row.length === areas.length;
    if (w >= h) {
      const width = last ? w : sum / h;
      let top = y;
      row.forEach((area, i) => {
        const height = i === row.length - 1 ? y + h - top : area / width;
        out.push({ x, y: top, w: width, h: height });
        top += height;
      });
      x += width;
      w -= width;
    } else {
      const height = last ? h : sum / w;
      let left = x;
      row.forEach((area, i) => {
        const width = i === row.length - 1 ? x + w - left : area / height;
        out.push({ x: left, y, w: width, h: height });
        left += width;
      });
      y += height;
      h -= height;
    }
    index += row.length;
  }
  return out;
}

/**
 * The map (M.ORCH-T3917): `roots` nested as boxes in `rect`, each box's children squarified inside it under its title
 * strip, sized by `size`. A box too small to hold its children draws without them.
 */
export function mapLayout(roots: readonly TicketNode[], rect: MapRect, size: MapSize = "leaves"): MapBox[] {
  const weights = mapWeights(roots, size);
  const boxes: MapBox[] = [];
  const place = (nodes: readonly TicketNode[], area: MapRect, depth: number, parentKey: string | null) => {
    const rects = squarify(
      nodes.map((node) => weights.get(node.key) ?? 1),
      area,
    );
    nodes.forEach((node, i) => {
      const r = rects[i];
      if (!r || r.w < MAP_MIN || r.h < MAP_MIN) return;
      const kids = node.children ?? [];
      const inner = { x: r.x + MAP_PAD, y: r.y + MAP_HEADER, w: r.w - 2 * MAP_PAD, h: r.h - MAP_HEADER - MAP_PAD };
      const container = kids.length > 0 && inner.w >= MAP_MIN && inner.h >= MAP_MIN;
      boxes.push({
        key: node.key,
        parentKey,
        depth,
        label: node.label,
        node: node.data?.kind === "ticket" ? node.data.node : null,
        container,
        ...r,
      });
      if (container) place(kids, inner, depth + 1, node.key);
    });
  };
  place(roots, rect, 0, null);
  return boxes;
}

/** The subtree under `key` (or every root when it is null or gone), for the map zoomed into that node. */
export function zoomRoots(roots: readonly TicketNode[], key: string | null): readonly TicketNode[] {
  if (key === null) return roots;
  const find = (nodes: readonly TicketNode[]): TicketNode | undefined => {
    for (const node of nodes) {
      if (node.key === key) return node;
      const hit = find(node.children ?? []);
      if (hit) return hit;
    }
    return undefined;
  };
  const hit = find(roots);
  return hit ? [hit] : roots;
}

/** The keys from the top down to `key`, for the map's way back out. */
export function zoomTrail(roots: readonly TicketNode[], key: string | null): TicketNode[] {
  if (key === null) return [];
  const walk = (nodes: readonly TicketNode[], trail: TicketNode[]): TicketNode[] | undefined => {
    for (const node of nodes) {
      const here = [...trail, node];
      if (node.key === key) return here;
      const hit = walk(node.children ?? [], here);
      if (hit) return hit;
    }
    return undefined;
  };
  return walk(roots, []) ?? [];
}

/** Where a box's status colours it: working, blocked, ready, closed or open (a repo is "repo"). */
export function mapTone(box: MapBox): string {
  const node = box.node;
  if (!node) return "repo";
  if (node.working) return "working";
  if (node.status === "closed") return "closed";
  if (node.blocked) return "blocked";
  return node.approval === "approved" ? "ready" : "open";
}

/** The requires arrows of the selected box: from it to each ticket it requires that the map draws. */
export function requiresArrows(
  boxes: readonly MapBox[],
  selectedKey: string | undefined,
): { from: MapBox; to: MapBox }[] {
  const from = boxes.find((box) => box.key === selectedKey);
  if (!from?.node) return [];
  const byId = new Map(boxes.flatMap((box) => (box.node ? [[box.node.id.toUpperCase(), box] as const] : [])));
  return from.node.blockedBy.flatMap((id) => {
    const to = byId.get(id.toUpperCase());
    return to && to !== from ? [{ from, to }] : [];
  });
}

/** The Tickets area's view: the nested tree or the map, and what the map's areas stand for. */
export interface TicketView {
  readonly view: "tree" | "map";
  readonly size: MapSize;
}

export const defaultTicketView: TicketView = { view: "tree", size: "leaves" };

/** Where login `login`'s view choice is kept on this machine. */
export const ticketViewKey = (login: string) => `orchestrator.tickets.view.${login || "global"}`;

/** A kept view choice read back; anything unreadable is the default. */
export function parseTicketView(text: string | null): TicketView {
  try {
    const value = JSON.parse(text ?? "null") as Partial<TicketView> | null;
    return {
      view: value?.view === "map" ? "map" : "tree",
      size: value?.size === "estimate" ? "estimate" : "leaves",
    };
  } catch {
    return defaultTicketView;
  }
}
