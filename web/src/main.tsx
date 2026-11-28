import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, Route, Routes } from 'react-router-dom'
import '@fontsource-variable/outfit'
import './index.css'
import { Layout } from './Layout'
import { HomePage } from './pages/HomePage'
import { LobbyPage } from './pages/LobbyPage'
import { ReplayPage } from './pages/ReplayPage'
import { TournamentPage } from './pages/TournamentPage'

// Yollar (gateway bilinmeyen uzantısız yolu index.html'e çevirir, DESIGN.md §8.17):
//   /          lobi aç
//   /l/:code   davet linki: katıl ya da (token varsa) lobiye dön
//   /m/:id     tekrar izleme (token istemez)
//   /t/:code   turnuva linki: katıl, ağaç, sırası gelince maç lobisi (§8.69)
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <BrowserRouter>
      <Routes>
        <Route element={<Layout />}>
          <Route path="/" element={<HomePage />} />
          <Route path="/l/:code" element={<LobbyPage />} />
          <Route path="/m/:id" element={<ReplayPage />} />
          <Route path="/t/:code" element={<TournamentPage />} />
          <Route path="*" element={<p>Sayfa bulunamadı.</p>} />
        </Route>
      </Routes>
    </BrowserRouter>
  </StrictMode>,
)
