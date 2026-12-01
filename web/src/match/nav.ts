// Yürünebilir ızgara (UYGULAMA.md §8.26): görselden bir kez çıkarılır (npm run navgrid → navgrid.json, 5 birimlik
// hücreler). Yollar motorun izinden ve yürüme grafiğinden (tracks.ts, DESIGN.md §17); burada sadece "nokta yürünebilir
// mi" kaldı (düğümdeki görsel dizilişin yerleri ve testler kullanır).
import { MAP_SIZE, type Point } from './geometry'
import grid from './navgrid.json'

const CELL = grid.cell
const N = grid.size

/** Yürünebilir hücre: 1. */
const open = new Uint8Array(N * N)
grid.rows.forEach((row, y) => {
  for (let x = 0; x < N; x++) open[y * N + x] = row[x] === '.' ? 1 : 0
})

/** Nokta yürünebilir bir hücrede mi (harita dışı: hayır). */
export function walkable(p: Point): boolean {
  if (p[0] < 0 || p[1] < 0 || p[0] >= MAP_SIZE || p[1] >= MAP_SIZE) return false
  const x = Math.floor(p[0] / CELL)
  const y = Math.floor(p[1] / CELL)
  return open[y * N + x] === 1
}
