# Connected calendars

The owner configures the app registrations in [the setup guide](../OWNER_SETUP_GUIDE.md). Calendar and Settings offer browser sign-in and cancellation. Refresh credentials use Windows DPAPI. The app caches appointments locally. Disconnect clears local credentials and cached events once pending changes have been resolved.

Select visible calendars and a default destination in Calendar. A new draft can use a different calendar. Save explicitly to create or update an appointment. The app shows local times and stores UTC. Ambiguous or invalid local times require a different input. Google and Microsoft return expanded occurrences in the two-month past to twelve-month future window. All-day events are read-only.

In Tasks & Projects, choose Add task to calendar, Add deadline to calendar or Schedule study session. Tasks and study sessions default to the estimated duration. Deadlines default to a 15-minute appointment at 09:00 on the due date. Edit the draft before saving. Manage calendar links lets you update or remove a link without deleting the appointment. These are calendar events, separate from provider task lists.

Pending edits remain queued offline. Compare versions retrieves the provider copy. Choose the local version to retry against that specific version, or use the remote version to discard the local edit and refresh. Provider rate limits postpone retries. Confirm deletion separately. A timer transition never writes an appointment.
