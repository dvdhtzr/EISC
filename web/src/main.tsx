import React from 'react';
import ReactDOM from 'react-dom/client';
import { BrowserRouter, Routes, Route, Navigate } from 'react-router-dom';
import App from './App';
import RoleQueue from './routes/RoleQueue';
import Coverage from './routes/Coverage';
import DelegatedReview from './routes/DelegatedReview';
import Coordinator from './routes/Coordinator';
import Accounts from './routes/Accounts';
import Documents from './routes/Documents';
import Evidence from './routes/Evidence';
import Findings from './routes/Findings';
import Visits from './routes/Visits';
import Submission from './routes/Submission';
import Changes from './routes/Changes';
import FollowUp from './routes/FollowUp';
import ServiceVisits from './routes/ServiceVisits';
import Claims from './routes/Claims';
import Transition from './routes/Transition';
import Inspections, { InspectionQueuePage } from './routes/Inspections';
import Exposures, { ExposurePage } from './routes/Exposures';
import Records from './routes/Records';
import Disposals from './routes/Disposals';
import Packet from './routes/Packet';
import Consents from './routes/Consents';
import Family from './routes/Family';
import Plan from './routes/Plan';
import PolicyValues from './routes/PolicyValues';
import BillingAuthority from './routes/BillingAuthority';
import Deposits from './routes/Deposits';
import Referrals from './routes/Referrals';
import CaseAccess from './routes/CaseAccess';
import CaseSupervision from './routes/CaseSupervision';
import CaseClosing from './routes/CaseClosing';
import CaseExports from './routes/CaseExports';
import Evaluation from './routes/Evaluation';
import BillingLine from './routes/BillingLine';
import BillingReview from './routes/BillingReview';
import DraftingReview from './routes/DraftingReview';
import EmergencyAccess from './routes/EmergencyAccess';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <BrowserRouter>
      <Routes>
        <Route path="/" element={<App />}>
          <Route index element={<Navigate to="/queue" replace />} />
          <Route path="queue" element={<RoleQueue />} />
          <Route path="referrals" element={<Referrals />} />
          <Route path="coverage" element={<Coverage />} />
          <Route path="delegated-reports" element={<DelegatedReview />} />
          <Route path="cases/:caseId/delegated-reports" element={<DelegatedReview />} />
          <Route path="emergency" element={<EmergencyAccess />} />
          <Route path="admin/emergency" element={<EmergencyAccess administration />} />
          <Route path="admin/accounts" element={<Accounts />} />
          <Route path="admin/disposals" element={<Disposals />} />
          <Route path="policy-values" element={<PolicyValues />} />
          <Route path="billing-authority" element={<BillingAuthority />} />
          <Route path="billing/deposits" element={<Deposits />} />
          <Route path="admin/assignments" element={<CaseAccess />} />
          <Route path="cases/:caseId/coordinator" element={<Coordinator />} />
          <Route path="cases/:caseId/documents" element={<Documents />} />
          <Route path="cases/:caseId/packet" element={<Packet />} />
          <Route path="cases/:caseId/findings" element={<Findings />} />
          <Route path="cases/:caseId/visits" element={<Visits />} />
          <Route path="cases/:caseId/submission" element={<Submission />} />
          <Route path="cases/:caseId/changes" element={<Changes />} />
          <Route path="cases/:caseId/follow-up" element={<FollowUp />} />
          <Route path="cases/:caseId/service-visits" element={<ServiceVisits />} />
          <Route path="cases/:caseId/transition" element={<Transition />} />
          <Route path="cases/:caseId/inspections" element={<Inspections />} />
          <Route path="cases/:caseId/records" element={<Records />} />
          <Route path="inspections" element={<InspectionQueuePage />} />
          <Route path="exposures" element={<Exposures />} />
          <Route path="exposures/:exposureId" element={<ExposurePage />} />
          <Route path="cases/:caseId/evidence" element={<Evidence />} />
          <Route path="cases/:caseId/family" element={<Family />} />
          <Route path="cases/:caseId/plan" element={<Plan />} />
          <Route path="cases/:caseId/consents" element={<Consents />} />
          <Route path="cases/:caseId/supervision" element={<CaseSupervision />} />
          <Route path="cases/:caseId/closing" element={<CaseClosing />} />
          <Route path="cases/:caseId/exports" element={<CaseExports />} />
          <Route path="cases/:caseId/evaluation" element={<Evaluation />} />
          <Route path="cases/:caseId/billing-review" element={<BillingReview />} />
          <Route path="cases/:caseId/claims" element={<Claims />} />
          <Route path="billing/lines/:lineId" element={<BillingLine />} />
          <Route path="cases/:caseId/ai" element={<DraftingReview />} />
          <Route path="cases/:caseId/ai/drafts/:draftId" element={<DraftingReview />} />
        </Route>
      </Routes>
    </BrowserRouter>
  </React.StrictMode>
);
