SCORM Factory resource folder (Windows)

Back up existing projects, custom templates, images, and output before replacing
anything. Copy the contents of this folder into C:\ScormFactory. Do not copy
over an application installation: this folder contains resources, not the app.

Templates contains the legacy assets and the versioned TemplateLibrary.
Projects is the starting location for new customer projects. It already
contains development tests. To restore those examples later, copy the
contents of the separate SCORM Factory Test folder into
C:\ScormFactory\Projects\development tests.

Install or build a version of the application that includes this folder and
project workflow. The app's packaged templatesettings.json must point to
C:\ScormFactory\Templates; the version in this repository already does so.
The app's recent-project and workspace settings live in its application data
directory, not in this folder. Select an output folder in the app before export.
