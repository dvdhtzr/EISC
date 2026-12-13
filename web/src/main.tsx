import React from 'react';
import ReactDOM from 'react-dom/client';
import { BrowserRouter, Routes, Route, Navigate } from 'react-router-dom';
import App from './App';
import RoleQueue from './routes/RoleQueue';
import Coordinator from './routes/Coordinator';
import Evaluation from './routes/Evaluation';
import BillingLine from './routes/BillingLine';
import DraftingReview from './routes/DraftingReview';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <BrowserRouter>
      <Routes>
        <Route path="/" element={<App />}>
          <Route index element={<Navigate to="/queue" replace />} />
          <Route path="queue" element={<RoleQueue />} />
          <Route path="cases/:caseId/coordinator" element={<Coordinator />} />
          <Route path="cases/:caseId/evaluation" element={<Evaluation />} />
          <Route path="billing/lines/:lineId" element={<BillingLine />} />
          <Route path="cases/:caseId/ai" element={<DraftingReview />} />
          <Route path="cases/:caseId/ai/drafts/:draftId" element={<DraftingReview />} />
        </Route>
      </Routes>
    </BrowserRouter>
  </React.StrictMode>
);
