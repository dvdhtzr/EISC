import {
  PageHeading,
  Panel,
  Notice
} from '../WorkspaceComponents';

export default function Queue() {
  return (
    <>
      <PageHeading
        eyebrow="YOUR WORKSPACE"
        title="Work queue"
        description="Your assignments and next actions."
      />
      <Panel title="Assigned work">
        <Notice>
          The authenticated workspace is ready.
          Operational queue data has not yet been connected.
          No assignment counts or case records are displayed
          until the local service supplies them.
        </Notice>
      </Panel>
    </>
  );
}
