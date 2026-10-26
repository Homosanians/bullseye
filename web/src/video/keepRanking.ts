/*
 * Who keeps a place first among a grid's simultaneous streams when tiles out of view keep their
 * sub streams open (the View option "Keep sub streams of all cameras open").
 *
 * Every tile out of view ranks after every tile in view (so a stream kept for a tile that is
 * not seen never takes the place of one that is), and among those out of view the tile nearest
 * the ones in view ranks first. Rank is the tile's place in the grid (`order`) for a tile in
 * view, and `OFF_SCREEN_RANK` plus its distance in places from the nearest tile in view for one
 * out of view.
 */
export const OFF_SCREEN_RANK = 1_000_000;

interface Member {
  order: number;
  seen: boolean;
  rank: number | null;
  reorder: (rank: number) => void;
}

export interface Membership {
  /** The tile came into view or left it. */
  seen: (seen: boolean) => void;
  leave: () => void;
}

/** Tells each tile of a grid the rank it holds its place with; the tiles hand it to `ConnectionSlots`. */
export class KeepRanking {
  private members = new Set<Member>();

  join(order: number, seen: boolean, reorder: (rank: number) => void): Membership {
    const member: Member = { order, seen, rank: null, reorder };
    this.members.add(member);
    return {
      seen: (next) => {
        if (member.seen === next) return;
        member.seen = next;
        this.recompute();
      },
      leave: () => {
        this.members.delete(member);
        this.recompute();
      },
    };
  }

  /** The rank a tile would ask for now. */
  rankOf(order: number, seen: boolean): number {
    if (seen) return order;
    let nearest = Infinity;
    for (const member of this.members) {
      if (member.seen) nearest = Math.min(nearest, Math.abs(member.order - order));
    }
    return OFF_SCREEN_RANK + (nearest === Infinity ? order : nearest);
  }

  /** Tells every tile whose rank changed. */
  recompute(): void {
    for (const member of [...this.members]) {
      const rank = this.rankOf(member.order, member.seen);
      if (rank === member.rank) continue;
      member.rank = rank;
      member.reorder(rank);
    }
  }
}
