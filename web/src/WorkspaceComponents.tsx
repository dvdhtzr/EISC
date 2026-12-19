import type { ReactNode } from 'react';

export function PageHeading({
  eyebrow, title, description, actions
}: {
  eyebrow?: string;
  title: string;
  description?: string;
  actions?: ReactNode;
}) {
  return (
    <header className="page-heading">
      <div>
        {eyebrow && <p className="eyebrow">{eyebrow}</p>}
        <h1>{title}</h1>
        {description && <p className="muted">{description}</p>}
      </div>
      {actions && <div className="action-row">{actions}</div>}
    </header>
  );
}

export function Panel({
  title, children
}: {
  title?: string;
  children: ReactNode;
}) {
  return (
    <section className="panel">
      {title && <h2>{title}</h2>}
      {children}
    </section>
  );
}

export function Notice({
  children
}: {
  children: ReactNode;
}) {
  return <div className="notice">{children}</div>;
}

export function EmptyState({
  message
}: {
  message: string;
}) {
  return <div className="empty-state">{message}</div>;
}

export function LoadingState({
  message = 'Loading workspace...'
}: {
  message?: string;
}) {
  return (
    <div className="empty-state" role="status">
      {message}
    </div>
  );
}

export function ErrorState({
  message, retry
}: {
  message: string;
  retry?: () => void;
}) {
  return (
    <div>
      <div className="error-message" role="alert">{message}</div>
      {retry && (
        <button className="secondary-button" onClick={retry}>
          Try again
        </button>
      )}
    </div>
  );
}
