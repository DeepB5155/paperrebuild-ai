import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from '../../components/layout/AppLayout';
import { ForgotPasswordPage } from '../../pages/Auth/ForgotPasswordPage';
import { LoginPage } from '../../pages/Auth/LoginPage';
import { RegisterPage } from '../../pages/Auth/RegisterPage';
import { CreateProjectPage } from '../../pages/CreateProject/CreateProjectPage';
import { DashboardPage } from '../../pages/Dashboard/DashboardPage';
import { SystemHealthPage } from '../../pages/Dashboard/SystemHealthPage';
import { FragmentLibraryPage } from '../../pages/Fragments/FragmentLibraryPage';
import { CandidateMatchesPage } from '../../pages/Matching/CandidateMatchesPage';
import { MultiPageOrganizerPage } from '../../pages/Projects/MultiPageOrganizerPage';
import { ProjectDetailPage } from '../../pages/Projects/ProjectDetailPage';
import { ProjectsPage } from '../../pages/Projects/ProjectsPage';
import { ReconstructionEditorPage } from '../../pages/Reconstruction/ReconstructionEditorPage';
import { ReconstructionSolverPage } from '../../pages/Reconstruction/ReconstructionSolverPage';
import { ResultPreviewExportPage } from '../../pages/Reconstruction/ResultPreviewExportPage';
import { RestorationIntelligencePage } from '../../pages/Restoration/RestorationIntelligencePage';
import { DocumentIntelligencePage } from '../../pages/Intelligence/DocumentIntelligencePage';
import { BillingAndUsagePage } from '../../pages/Commercial/BillingAndUsagePage';
import { TeamsAndReviewsPage } from '../../pages/Commercial/TeamsAndReviewsPage';
import { DeveloperApiPage } from '../../pages/Commercial/DeveloperApiPage';
import { AdminPortalPage } from '../../pages/Commercial/AdminPortalPage';
import { ProfileSettingsPage } from '../../pages/Settings/ProfileSettingsPage';
import { SegmentationPage } from '../../pages/Segmentation/SegmentationPage';
import { UploadWorkspacePage } from '../../pages/UploadWorkspace/UploadWorkspacePage';
import { V2WorkspacePage } from '../../pages/V2/V2WorkspacePage';
import { ProtectedRoute } from './ProtectedRoute';

function ComingSoonPage({ title, phase }: { title: string; phase: string }) {
  return (
    <div className="max-w-2xl mx-auto rounded-xl border border-slate-800 bg-slate-900/50 p-6">
      <h1 className="text-xl font-semibold text-slate-100">{title}</h1>
      <p className="text-sm text-slate-400 mt-2">
        Scheduled for {phase}.
      </p>
    </div>
  );
}

export function AppRouter() {
  return (
    <BrowserRouter>
      <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route path="/register" element={<RegisterPage />} />
        <Route path="/forgot-password" element={<ForgotPasswordPage />} />

        <Route element={<ProtectedRoute />}>
          <Route element={<AppLayout />}>
            <Route path="/" element={<DashboardPage />} />
            <Route path="/projects" element={<ProjectsPage />} />
            <Route path="/projects/:projectId" element={<ProjectDetailPage />} />
            <Route path="/projects/:projectId/uploads" element={<UploadWorkspacePage />} />
            <Route path="/projects/:projectId/segmentation" element={<SegmentationPage />} />
            <Route path="/projects/:projectId/fragments" element={<FragmentLibraryPage />} />
            <Route path="/projects/:projectId/matches" element={<CandidateMatchesPage />} />
            <Route path="/projects/:projectId/reconstruct" element={<ReconstructionSolverPage />} />
            <Route path="/projects/:projectId/editor" element={<ReconstructionEditorPage />} />
            <Route path="/projects/:projectId/export" element={<ResultPreviewExportPage />} />
            <Route path="/projects/:projectId/organize" element={<MultiPageOrganizerPage />} />
            <Route path="/projects/:projectId/restoration" element={<RestorationIntelligencePage />} />
            <Route path="/projects/:projectId/intelligence" element={<DocumentIntelligencePage />} />
            <Route path="/new" element={<CreateProjectPage />} />
            <Route path="/v2" element={<V2WorkspacePage />} />
            <Route path="/billing" element={<BillingAndUsagePage />} />
            <Route path="/teams" element={<TeamsAndReviewsPage />} />
            <Route path="/developer" element={<DeveloperApiPage />} />
            <Route path="/admin" element={<AdminPortalPage />} />
            <Route path="/history" element={<ComingSoonPage title="Processing History" phase="Phase 9–12" />} />
            <Route path="/system" element={<SystemHealthPage />} />
            <Route path="/settings" element={<ProfileSettingsPage />} />
          </Route>
        </Route>

        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </BrowserRouter>
  );
}
