/** LLM Prompt Enhancer: the 'LLM Enhancer' bottom tab (model, instruction, Try it), its Setup and Edit popups,
 * the 'LLM' temperature dropdown in the bottom bar, the Add button in the parameter group, and the three prompt lines in the image info. */
class LLMPromptEnhancerUI {

    constructor() {
        /** The settings as last loaded from the server. */
        this.settings = null;
        /** Whether this user may change the settings. */
        this.canEdit = false;
        /** Provider shown in the Setup popup. */
        this.shownProvider = null;
        /** Whether Save in Setup should remove the shown provider's stored key. */
        this.clearKeyPending = false;
        /** Bottom bar temperature range {low, high, family}. */
        this.range = { low: 0.2, high: 1.2, family: '' };
        /** Whether a Try it run is going. */
        this.trying = false;
        /** The Try it run to stop at the next expansion. */
        this.stopTry = false;
    }

    /** Group toggle checkbox of the parameter group. */
    groupToggle() {
        return document.getElementById('input_group_content_llmpromptenhancer_toggle');
    }

    /** The temperature parameter's number box. */
    tempInput() {
        return document.getElementById('input_llmenhancecreativity');
    }

    /** A '?' button plus its popover (Swarm's own), for a field of ours. */
    help(id, name, text) {
        let pop = makeGenericPopover(id, name, 'LLM Enhancer', text, '');
        let holder = document.getElementById('llmpe_popovers');
        if (holder && !document.getElementById(`popover_${id}`)) {
            holder.insertAdjacentHTML('beforeend', pop);
        }
        return `<span class="auto-input-qbutton info-popover-button" onclick="doPopover('${id}', arguments[0])">?</span>`;
    }

    // ---------------------------------------------------------------- bottom tab

    /** Adds the bottom tab (after Image History), the popovers holder and the two popups. */
    injectTab() {
        let nav = document.getElementById('bottombartabcollection');
        let content = document.getElementById('t2i_bottom_bar_content');
        if (!nav || !content || document.getElementById('llmpe_tab')) {
            return;
        }
        document.body.insertAdjacentHTML('beforeend', `<div id="llmpe_popovers"></div>`);
        let li = document.createElement('li');
        li.className = 'nav-item';
        li.setAttribute('role', 'presentation');
        li.innerHTML = `<a class="nav-link translate" data-bs-toggle="tab" href="#llmpe_tab" id="llmpe_tab_button" aria-selected="false" tabindex="-1" role="tab">LLM Enhancer</a>`;
        nav.appendChild(li);
        let pane = document.createElement('div');
        pane.className = 'tab-pane genpage-bottom-tab';
        pane.id = 'llmpe_tab';
        pane.setAttribute('role', 'tabpanel');
        pane.innerHTML = this.tabHtml();
        content.appendChild(pane);
        document.body.insertAdjacentHTML('beforeend', this.setupModalHtml() + this.editModalHtml());
        let navLink = li.querySelector('a');
        if (typeof genTabLayout !== 'undefined' && genTabLayout) {
            let tab = new MovableGenTab(navLink, genTabLayout);
            genTabLayout.managedTabs.push(tab);
            if (genTabLayout.managedTabContainers.length > 0) {
                tab.contentElem.style.height = '100%';
                tab.contentElem.style.width = '100%';
                if (!genTabLayout.managedTabContainers.includes(tab.contentElem.parentElement)) {
                    genTabLayout.managedTabContainers.push(tab.contentElem.parentElement);
                }
                tab.update();
                tab.navElem.addEventListener('click', () => browserUtil.makeVisible(tab.contentElem));
                genTabLayout.reapplyPositions();
            }
        }
        navLink.addEventListener('click', () => {
            this.loadSettings();
            this.refreshKind();
        });
        this.hookTab();
    }

    /** Markup of the bottom tab. */
    tabHtml() {
        this.help('llmpe_try_seed', 'Wildcard seed', '-1 (the dice): a fresh wildcard fill for every expansion.<br>A number: that one fill for all expansions - the same interpreted prompt and the same instruction picks, so you see only what the model varies. The recycle button takes the wildcard seed of the image shown.');
        let seedBox = makeNumberInput(null, 'llmpe_try_seed', 'llmpe_try_seed', 'Wildcard seed', '', -1, -1, 2147483647, 1, 'seed', false, true);
        return `<div class="llmpe-tab">
            <div class="llmpe-col">
            <div class="llmpe-line">
                <button class="basic-button" id="llmpe_setup_button">Setup</button>
                <span id="llmpe_readonly_note" class="llmpe-hint" style="display:none">Only an admin can change these settings.</span>
                <label for="llmpe_model">Model ${this.help('llmpe_model', 'Model', 'The language model that rewrites your prompts. List asks the server which models it has and opens the list. Takes effect when you click Save (with LM Studio, Save also unloads the other models and loads this one).')}</label>
                <select id="llmpe_model" class="auto-dropdown"></select>
                <button class="basic-button" id="llmpe_list_models">List</button>
                <span class="llmpe-pair"><input type="checkbox" id="llmpe_wc_examples"> <label for="llmpe_wc_examples">Wildcard examples ${this.help('llmpe_wc_examples', 'Wildcard examples', 'Only matters in the \'Once per Generate\' mode, where the model sees wildcards instead of their picks: it then gets a few lines of each wildcard file, so it knows what a placeholder stands for.')}</label></span>
                <button class="basic-button" id="llmpe_save">Save</button>
            </div>
            <div class="llmpe-line">
                <span id="llmpe_models_state" class="llmpe-hint"></span>
                <span id="llmpe_save_state" class="llmpe-hint"></span>
            </div>
            <div class="llmpe-line">
                <label>Instruction ${this.help('llmpe_instruction', 'Instruction', 'What the model is told to do with each prompt (its system message). There are two: Flux2 Klein (pictures, instruction_flux2klein.txt) and MiniMax H3 (videos, instruction_minimax_h3.txt), both in Swarm\'s Data folder under LLMPromptEnhancer - plain text files you can also edit in Notepad++: a tab there is 3 spaces in the Edit popup. Lines starting with # are normal text and are sent to the model.<br>A generation picks by itself: MiniMax H3 when the video model (or the main model) is H3, else Flux2 Klein. The dropdown here follows the models too; pick the other one to look at or edit it.<br>MiniMax H3: the start picture (Init Image) goes to the model with the prompt, so the model must be able to read pictures; {seconds} in the instruction becomes the video length from Video Frames.<br>Swarm wildcards work in both, eg <code>Use these colours only for her clothes; you don\'t have to use all of them: &lt;wildcard:Data/Colour&gt;, &lt;wildcard:Data/Colour&gt;</code> - filled in for every image with the image\'s wildcard seed, so the model gets real dice rolls (a model asked to pick a colour always picks the same few).<br>Saving takes effect from the next image on.')}</label>
                <select id="llmpe_kind" class="auto-dropdown"><option value="flux2klein">Flux2 Klein</option><option value="h3">MiniMax H3</option></select>
                <button class="basic-button" id="llmpe_edit_instruction">Edit</button>
                <span id="llmpe_instruction_info" class="llmpe-hint"></span>
            </div>
            <div id="llmpe_instruction_preview" class="llmpe-preview"></div>
            </div>
            <div class="llmpe-col">
            <div class="llmpe-line">
                <b class="llmpe-title">Try it</b> ${this.help('llmpe_try_prompt', 'Try it', 'Runs your prompt through the whole thing like a generation would - wildcards filled in (in the prompt and in the instruction), then the model - as many times as Expansions says, with the saved model and settings and the temperature from the bottom bar / parameter group. Each result shows its wildcard seed, the prompt after the wildcards (Interpreted) and what the model made of it (Enhanced).')}
                <label for="llmpe_try_count">Expansions ${this.help('llmpe_try_count', 'Expansions', 'How many times the prompt is enhanced. At least 3: one answer says nothing about what the model does with a prompt.')}</label>
                <input type="number" id="llmpe_try_count" class="auto-text llmpe-num" min="3" max="20" step="1" value="3">
                ${seedBox}
                <button class="basic-button" id="llmpe_try_run">Enhance</button>
                <span id="llmpe_try_state" class="llmpe-hint"></span>
            </div>
            <textarea id="llmpe_try_prompt" class="auto-text-block llmpe-try-prompt" rows="2" placeholder="Prompt to try, eg: a cat in a &lt;wildcard:hats&gt; on a rooftop"></textarea>
            <div id="llmpe_try_out" class="llmpe-try-out"></div>
            </div>
        </div>`;
    }

    /** Markup of the Setup popup (Swarm's modal markup). */
    setupModalHtml() {
        return `<div class="modal" tabindex="-1" role="dialog" id="llmpe_setup_modal"><div class="modal-dialog" role="document"><div class="modal-content">
            <div class="modal-header"><h5 class="modal-title">LLM Enhancer Setup</h5></div>
            <div class="modal-body llmpe-modal-body">
                <div class="llmpe-row">
                    <label for="llmpe_provider">Provider ${this.help('llmpe_provider', 'Provider', 'Which kind of server runs the model: LM Studio, Ollama, OpenRouter (online, needs an API key) or any other server that speaks the OpenAI chat API.')}</label>
                    <select id="llmpe_provider" class="auto-dropdown"></select>
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_url">Server URL ${this.help('llmpe_url', 'Server URL', 'Address of the server\'s OpenAI-compatible API, ending in /v1 - eg http://192.168.1.20:1234/v1 for LM Studio on another PC. Default puts the provider\'s usual address on this PC back.')}</label>
                    <input type="text" id="llmpe_url" class="auto-text" spellcheck="false" autocomplete="off">
                    <button class="basic-button" id="llmpe_url_default">Default</button>
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_key">API key ${this.help('llmpe_key', 'API key', 'Only for servers that need one (OpenRouter). Stored on the Swarm server, never sent back to the browser. Remove deletes the stored key when you Save.')}</label>
                    <input type="password" id="llmpe_key" class="auto-text" spellcheck="false" autocomplete="new-password">
                    <button class="basic-button" id="llmpe_key_clear">Remove</button>
                    <span id="llmpe_key_state" class="llmpe-hint"></span>
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_max_tokens">Max answer length ${this.help('llmpe_max_tokens', 'Max answer length', 'The longest answer the model may give, in tokens (a token is about 3/4 of a word). Thinking models need much more, as their thinking counts too.')}</label>
                    <input type="number" id="llmpe_max_tokens" class="auto-text llmpe-num" min="16" max="32000" step="1">
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_timeout">Timeout ${this.help('llmpe_timeout', 'Timeout', 'Seconds to wait for an answer before giving up. The first request after a model change can take long, as the server loads the model.')}</label>
                    <input type="number" id="llmpe_timeout" class="auto-text llmpe-num" min="5" max="3600" step="1">
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_on_error">If the LLM fails ${this.help('llmpe_on_error', 'If the LLM fails', 'While generating: stop the image with the error, or generate it with the prompt as it is (the error is then noted in the image info).')}</label>
                    <select id="llmpe_on_error" class="auto-dropdown">
                        <option value="stop">Stop with the error</option>
                        <option value="original">Generate with the unchanged prompt</option>
                    </select>
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_min_p">Min P ${this.help('llmpe_min_p', 'Min P', 'Drops very unlikely words, so you can run a higher temperature without the model drifting into nonsense.<br>Higher (0.1-0.2): stricter, less varied.<br>Lower (0.01-0.03): more variety, more nonsense at high temperatures.<br>0 = off. 0.05 is the usual value.<br>Sent with every request; servers that don\'t know it ignore it.')}</label>
                    <input type="number" id="llmpe_min_p" class="auto-text llmpe-num" min="0" max="1" step="0.01">
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_temp_in_bar">Temp in bottom bar ${this.help('llmpe_temp_in_bar', 'Temp in bottom bar', 'Shows the \'LLM\' dropdown next to the model in the bottom bar: it shows the temperature in use and sets it; Off switches the enhancer off.')}</label>
                    <input type="checkbox" id="llmpe_temp_in_bar">
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_range_by_family">Range by model family ${this.help('llmpe_range_by_family', 'Range by model family', 'The bottom bar offers the temperatures that suit the model\'s family: Mistral 0.2-1.0, Gemma 0.5-1.5 (the family as LM Studio reports it, else from the model name). Other families, or when this is off: the range below.')}</label>
                    <input type="checkbox" id="llmpe_range_by_family">
                </div>
                <div class="llmpe-row">
                    <label for="llmpe_temp_low">Temperature range ${this.help('llmpe_temp_range', 'Temperature range', 'Lowest and highest temperature the bottom bar offers.<br>Lower (0.2-0.5): stays close to your prompt, results are similar to each other, tame.<br>Higher (0.9-1.2): more variety, longer prompts, strays further from what you wrote.<br>0.7 is the middle.<br>Model families differ: Mistral about the same, maybe a little lower (0.2-1.0); Gemma about 0.3 higher; Qwen and Llama no change; fine-tunes follow their base model.')}</label>
                    <input type="number" id="llmpe_temp_low" class="auto-text llmpe-num" min="0" max="2" step="0.1">
                    <span>to</span>
                    <input type="number" id="llmpe_temp_high" class="auto-text llmpe-num" min="0" max="2" step="0.1">
                </div>
            </div>
            <div class="modal-footer">
                <span class="modal_error_bottom" id="llmpe_setup_error"></span>
                <button type="button" class="btn btn-primary basic-button" id="llmpe_setup_save">Save</button>
                <button type="button" class="btn btn-secondary basic-button" id="llmpe_setup_cancel">Cancel</button>
            </div>
        </div></div></div>`;
    }

    /** Markup of the instruction editor popup. */
    editModalHtml() {
        return `<div class="modal" tabindex="-1" role="dialog" id="llmpe_edit_modal"><div class="modal-dialog llmpe-edit-dialog" role="document"><div class="modal-content llmpe-edit-content">
            <div class="modal-header llmpe-drag"><h5 class="modal-title">Edit LLM Instruction</h5></div>
            <div class="modal-body llmpe-edit-body">
                <div class="llmpe-hint" id="llmpe_edit_path"></div>
                <textarea id="llmpe_edit_text" class="auto-text auto-text-block llmpe-edit-text" rows="25" spellcheck="false"></textarea>
            </div>
            <div class="modal-footer">
                <span class="modal_error_bottom" id="llmpe_edit_error"></span>
                <button type="button" class="btn btn-primary basic-button" id="llmpe_edit_save">Save</button>
                <button type="button" class="btn btn-secondary basic-button" id="llmpe_edit_cancel">Cancel</button>
            </div>
        </div></div></div>`;
    }

    /** Hooks up the tab's and popups' controls. */
    hookTab() {
        getRequiredElementById('llmpe_setup_button').addEventListener('click', () => this.openSetup());
        getRequiredElementById('llmpe_list_models').addEventListener('click', () => this.listModels());
        getRequiredElementById('llmpe_save').addEventListener('click', () => this.saveTab());
        getRequiredElementById('llmpe_edit_instruction').addEventListener('click', () => this.openEditor());
        getRequiredElementById('llmpe_kind').addEventListener('change', () => this.loadInstructionPreview());
        // The dropdown follows the models: main model, video model, and the Image To Video group being switched on or off.
        document.addEventListener('change', e => {
            let id = e.target && e.target.id ? e.target.id : '';
            if (id == 'input_model' || id == 'input_videomodel' || id.toLowerCase().includes('imagetovideo')) {
                this.refreshKind();
            }
        });
        getRequiredElementById('llmpe_try_run').addEventListener('click', () => this.tryIt());
        // Swarm's recycle button only knows parameters: ours takes the shown image's wildcard seed.
        let reuse = document.querySelector('#llmpe_tab .seed-reuse-button');
        if (reuse) {
            reuse.removeAttribute('onclick');
            reuse.title = 'Reuse the wildcard seed of the image shown';
            reuse.addEventListener('click', () => {
                if (!currentMetadataVal) {
                    return;
                }
                try {
                    let params = JSON.parse(currentMetadataVal).sui_image_params;
                    if (params && 'wildcardseed' in params) {
                        getRequiredElementById('llmpe_try_seed').value = params.wildcardseed;
                    }
                }
                catch (e) {
                }
            });
        }
        getRequiredElementById('llmpe_provider').addEventListener('change', () => {
            this.rememberProviderEdits();
            this.shownProvider = getRequiredElementById('llmpe_provider').value;
            this.showProvider();
            let pending = this.settings.providers[this.shownProvider].pending_key;
            if (pending) {
                getRequiredElementById('llmpe_key').value = pending;
            }
        });
        getRequiredElementById('llmpe_url_default').addEventListener('click', () => {
            getRequiredElementById('llmpe_url').value = this.settings.providers[this.shownProvider].default_url;
        });
        getRequiredElementById('llmpe_key_clear').addEventListener('click', () => {
            getRequiredElementById('llmpe_key').value = '';
            this.clearKeyPending = true;
            getRequiredElementById('llmpe_key_state').textContent = 'removed when you Save';
        });
        getRequiredElementById('llmpe_setup_save').addEventListener('click', () => this.saveSetup());
        getRequiredElementById('llmpe_setup_cancel').addEventListener('click', () => $('#llmpe_setup_modal').modal('hide'));
        getRequiredElementById('llmpe_edit_save').addEventListener('click', () => this.saveEditor());
        getRequiredElementById('llmpe_edit_cancel').addEventListener('click', () => $('#llmpe_edit_modal').modal('hide'));
        this.hookEditorBox();
        this.hookPreviewBox();
    }

    /** Loads the settings, then fills the tab and the bottom bar. */
    loadSettings(after = null) {
        genericRequest('LLMPromptEnhancerGetSettings', {}, data => {
            this.settings = data.settings;
            this.canEdit = data.can_edit;
            this.fillTab();
            this.loadRange();
            if (after) {
                after();
            }
        }, 0, e => {
            console.log(`LLM Prompt Enhancer: could not load settings: ${e}`);
        });
    }

    /** The current provider's stored settings. */
    current() {
        return this.settings.providers[this.settings.provider];
    }

    /** Fills the tab from this.settings. */
    fillTab() {
        let s = this.settings;
        let p = this.current();
        let select = getRequiredElementById('llmpe_model');
        let chosen = select.value || p.model;
        if (![...select.options].some(o => o.value == p.model)) {
            select.innerHTML = '';
            let option = document.createElement('option');
            option.value = p.model;
            option.textContent = p.model || '(no model chosen - click List)';
            select.appendChild(option);
            chosen = p.model;
        }
        select.value = chosen;
        getRequiredElementById('llmpe_wc_examples').checked = s.wildcard_examples;
        let setup = getRequiredElementById('llmpe_setup_button');
        let needsSetup = !p.url || !p.model;
        setup.textContent = needsSetup ? 'Click here first to set up your LLM' : 'Setup';
        setup.classList.toggle('llmpe-setup-needed', needsSetup);
        setup.style.display = this.canEdit ? '' : 'none';
        getRequiredElementById('llmpe_readonly_note').style.display = this.canEdit ? 'none' : '';
        for (let id of ['llmpe_model', 'llmpe_list_models', 'llmpe_wc_examples', 'llmpe_save', 'llmpe_edit_instruction']) {
            getRequiredElementById(id).disabled = !this.canEdit;
        }
    }

    /** Asks the server which models the current provider has and opens the dropdown. */
    listModels() {
        let state = getRequiredElementById('llmpe_models_state');
        state.textContent = 'asking...';
        genericRequest('LLMPromptEnhancerListModels', { provider: this.settings.provider }, data => {
            let select = getRequiredElementById('llmpe_model');
            let current = select.value;
            select.innerHTML = '';
            if (current && !data.models.includes(current)) {
                let keep = document.createElement('option');
                keep.value = current;
                keep.textContent = `${current} (not on the server)`;
                select.appendChild(keep);
            }
            for (let model of data.models) {
                let option = document.createElement('option');
                option.value = model;
                let label = data.labels ? data.labels[model] : null;
                option.textContent = label ? `${model}  —  ${label}` : model;
                select.appendChild(option);
            }
            select.value = current;
            if (!select.value && select.options.length > 0) {
                select.selectedIndex = 0;
            }
            state.textContent = data.models.length == 0 ? 'the server has no models' : `${data.models.length} models - pick one, then Save`;
            if (data.models.length > 0) {
                this.popOpen(select);
            }
        }, 0, e => {
            state.textContent = e;
        });
    }

    /** Opens a dropdown's list: showPicker() where the browser has it, else shows it as an open list until a pick. */
    popOpen(select) {
        select.focus();
        try {
            select.showPicker();
            return;
        }
        catch (e) {
        }
        select.size = Math.min(select.options.length, 15);
        let close = () => {
            select.size = 0;
            select.removeEventListener('change', close);
            select.removeEventListener('blur', close);
        };
        select.addEventListener('change', close);
        select.addEventListener('blur', close);
    }

    /** Saves the tab's model and the wildcard examples box. */
    saveTab() {
        let state = getRequiredElementById('llmpe_save_state');
        state.textContent = 'saving...';
        genericRequest('LLMPromptEnhancerSaveSettings', {
            provider: this.settings.provider,
            model: getRequiredElementById('llmpe_model').value,
            wildcard_examples: getRequiredElementById('llmpe_wc_examples').checked
        }, data => {
            this.settings = data.settings;
            this.fillTab();
            this.afterSave(state);
        }, 0, e => {
            state.textContent = e;
        });
    }

    /** After a save: with LM Studio, swap the model (unload the others, load this one); then the bottom bar range. */
    afterSave(state) {
        let saved = 'Saved.';
        state.textContent = saved;
        if (this.settings.provider == 'lmstudio' && this.current().model) {
            state.textContent = `${saved} Switching the model in LM Studio...`;
            genericRequest('LLMPromptEnhancerSwitchModel', {}, sw => {
                state.textContent = sw.message ? `${saved} ${sw.message}.` : saved;
                this.loadRange();
            }, 0, e => {
                state.textContent = `${saved} Model switch failed: ${e}`;
            });
        }
        else {
            this.loadRange();
        }
    }

    // ---------------------------------------------------------------- Setup popup

    /** Opens the Setup popup with the saved values. */
    openSetup() {
        this.loadSettings(() => {
            let s = this.settings;
            let select = getRequiredElementById('llmpe_provider');
            select.innerHTML = '';
            for (let id of Object.keys(s.providers)) {
                let option = document.createElement('option');
                option.value = id;
                option.textContent = s.providers[id].name;
                select.appendChild(option);
            }
            select.value = s.provider;
            this.shownProvider = s.provider;
            this.showProvider();
            getRequiredElementById('llmpe_max_tokens').value = s.max_tokens;
            getRequiredElementById('llmpe_timeout').value = s.timeout_seconds;
            getRequiredElementById('llmpe_on_error').value = s.on_error;
            getRequiredElementById('llmpe_min_p').value = s.min_p;
            getRequiredElementById('llmpe_temp_in_bar').checked = s.temp_in_bar;
            getRequiredElementById('llmpe_range_by_family').checked = s.range_by_family;
            getRequiredElementById('llmpe_temp_low').value = s.temp_low;
            getRequiredElementById('llmpe_temp_high').value = s.temp_high;
            getRequiredElementById('llmpe_setup_error').textContent = '';
            $('#llmpe_setup_modal').modal('show');
        });
    }

    /** Shows the selected provider's URL and key state. */
    showProvider() {
        this.clearKeyPending = false;
        let p = this.settings.providers[this.shownProvider];
        getRequiredElementById('llmpe_url').value = p.url;
        getRequiredElementById('llmpe_key').value = '';
        getRequiredElementById('llmpe_key').placeholder = p.has_key ? '(a key is stored - type to replace it)' : (this.shownProvider == 'openrouter' ? 'required for OpenRouter' : 'usually not needed');
        getRequiredElementById('llmpe_key_state').textContent = p.has_key ? 'key stored' : '';
    }

    /** Keeps the edits of the shown provider (so switching back and forth keeps them). */
    rememberProviderEdits() {
        if (!this.shownProvider) {
            return;
        }
        let p = this.settings.providers[this.shownProvider];
        p.url = getRequiredElementById('llmpe_url').value.trim();
        p.pending_key = getRequiredElementById('llmpe_key').value.trim();
    }

    /** Saves the Setup popup. */
    saveSetup() {
        let error = getRequiredElementById('llmpe_setup_error');
        let key = getRequiredElementById('llmpe_key').value.trim();
        let input = {
            provider: this.shownProvider,
            url: getRequiredElementById('llmpe_url').value.trim(),
            max_tokens: parseInt(getRequiredElementById('llmpe_max_tokens').value) || 400,
            timeout_seconds: parseInt(getRequiredElementById('llmpe_timeout').value) || 120,
            on_error: getRequiredElementById('llmpe_on_error').value,
            min_p: parseFloat(getRequiredElementById('llmpe_min_p').value) || 0,
            temp_in_bar: getRequiredElementById('llmpe_temp_in_bar').checked,
            range_by_family: getRequiredElementById('llmpe_range_by_family').checked,
            temp_low: parseFloat(getRequiredElementById('llmpe_temp_low').value),
            temp_high: parseFloat(getRequiredElementById('llmpe_temp_high').value)
        };
        if (isNaN(input.temp_low)) {
            input.temp_low = 0.2;
        }
        if (isNaN(input.temp_high)) {
            input.temp_high = 1.2;
        }
        if (key != '') {
            input.api_key = key;
        }
        else if (this.clearKeyPending) {
            input.clear_api_key = true;
        }
        error.textContent = 'saving...';
        genericRequest('LLMPromptEnhancerSaveSettings', input, data => {
            this.clearKeyPending = false;
            this.settings = data.settings;
            // a different provider has its own model list
            getRequiredElementById('llmpe_model').innerHTML = '';
            this.fillTab();
            $('#llmpe_setup_modal').modal('hide');
            this.afterSave(getRequiredElementById('llmpe_save_state'));
        }, 0, e => {
            error.textContent = e;
        });
    }

    // ---------------------------------------------------------------- instruction

    /** The page's generate parameters, as a generation would send them (null if Swarm can't give them right now). */
    pageInput() {
        try {
            return getGenInput();
        }
        catch (e) {
            console.log(`LLM Prompt Enhancer: could not read the page's parameters: ${e}`);
            return null;
        }
    }

    /** The instruction the dropdown shows: flux2klein or h3. */
    currentKind() {
        let elem = document.getElementById('llmpe_kind');
        return elem ? elem.value : 'flux2klein';
    }

    /** Sets the dropdown to the instruction the current models use (as a generation picks it), then shows that instruction. */
    refreshKind() {
        let input = this.pageInput() || {};
        genericRequest('LLMPromptEnhancerKind', { model: input.model || '', videomodel: input.videomodel || '' }, data => {
            getRequiredElementById('llmpe_kind').value = data.kind;
            this.loadInstructionPreview();
        }, 0, e => {
            getRequiredElementById('llmpe_instruction_info').textContent = e;
        });
    }

    /** Shows the first lines of the instruction and its line count. */
    loadInstructionPreview() {
        genericRequest('LLMPromptEnhancerGetInstruction', { kind: this.currentKind() }, data => {
            let lines = data.text.replaceAll('\r\n', '\n').split('\n');
            while (lines.length > 0 && lines[lines.length - 1].trim() == '') {
                lines.pop();
            }
            getRequiredElementById('llmpe_instruction_preview').textContent = lines.join('\n');
            getRequiredElementById('llmpe_instruction_info').textContent = `${lines.length} lines`;
        }, 0, e => {
            getRequiredElementById('llmpe_instruction_info').textContent = e;
        });
    }

    /** Opens the instruction editor. */
    openEditor() {
        let kind = this.currentKind();
        genericRequest('LLMPromptEnhancerGetInstruction', { kind: kind }, data => {
            this.editKind = kind;
            document.querySelector('#llmpe_edit_modal .modal-title').textContent = `Edit LLM Instruction - ${kind == 'h3' ? 'MiniMax H3' : 'Flux2 Klein'}`;
            getRequiredElementById('llmpe_edit_text').value = data.text.replaceAll('\r\n', '\n');
            getRequiredElementById('llmpe_edit_path').textContent = `${data.path} - 3 spaces at a line start = 1 tab in the file`;
            getRequiredElementById('llmpe_edit_error').textContent = '';
            this.placeEditor();
            $('#llmpe_edit_modal').modal('show');
        }, 0, e => showError(e));
    }

    /** Reads a remembered size/position (this browser only). */
    static recall(key) {
        try {
            return JSON.parse(localStorage.getItem(key));
        }
        catch (e) {
            return null;
        }
    }

    /** Remembers a size/position (this browser only). */
    static remember(key, value) {
        try {
            localStorage.setItem(key, JSON.stringify(value));
        }
        catch (e) {
        }
    }

    /** Puts the editor where and how big it was last time (first time: 90% of the window, centred), kept inside the window. */
    placeEditor() {
        let dialog = document.querySelector('#llmpe_edit_modal .modal-dialog');
        let content = dialog.querySelector('.modal-content');
        let box = LLMPromptEnhancerUI.recall('llmpe_edit_box') || {};
        let width = Math.min(box.width || window.innerWidth * 0.9, window.innerWidth - 20);
        let height = Math.min(box.height || window.innerHeight * 0.85, window.innerHeight - 20);
        let left = box.left ?? (window.innerWidth - width) / 2;
        let top = box.top ?? (window.innerHeight - height) / 2;
        left = Math.max(0, Math.min(left, window.innerWidth - 100));
        top = Math.max(0, Math.min(top, window.innerHeight - 50));
        content.style.width = `${Math.max(300, width)}px`;
        content.style.height = `${Math.max(200, height)}px`;
        dialog.style.left = `${left}px`;
        dialog.style.top = `${top}px`;
    }

    /** Makes the editor popup movable by its title bar and resizable from its corner; size and position are remembered. */
    hookEditorBox() {
        let modal = getRequiredElementById('llmpe_edit_modal');
        let dialog = modal.querySelector('.modal-dialog');
        let content = dialog.querySelector('.modal-content');
        let header = dialog.querySelector('.modal-header');
        let save = () => {
            if (modal.style.display == 'none' || content.offsetWidth == 0) {
                return;
            }
            LLMPromptEnhancerUI.remember('llmpe_edit_box', { left: dialog.offsetLeft, top: dialog.offsetTop, width: content.offsetWidth, height: content.offsetHeight });
        };
        header.addEventListener('mousedown', e => {
            if (e.button != 0) {
                return;
            }
            let startX = e.clientX, startY = e.clientY, startLeft = dialog.offsetLeft, startTop = dialog.offsetTop;
            let move = ev => {
                dialog.style.left = `${Math.max(0, Math.min(startLeft + ev.clientX - startX, window.innerWidth - 100))}px`;
                dialog.style.top = `${Math.max(0, Math.min(startTop + ev.clientY - startY, window.innerHeight - 50))}px`;
            };
            let up = () => {
                document.removeEventListener('mousemove', move);
                document.removeEventListener('mouseup', up);
                save();
            };
            document.addEventListener('mousemove', move);
            document.addEventListener('mouseup', up);
            e.preventDefault();
        });
        let timer = null;
        new ResizeObserver(() => {
            clearTimeout(timer);
            timer = setTimeout(save, 300);
        }).observe(content);
    }

    /** The instruction box keeps the height it was dragged to (this browser only). */
    hookPreviewBox() {
        let preview = getRequiredElementById('llmpe_instruction_preview');
        let saved = LLMPromptEnhancerUI.recall('llmpe_preview_height');
        if (saved) {
            preview.style.height = `${saved}px`;
        }
        let timer = null;
        new ResizeObserver(() => {
            if (preview.offsetHeight == 0) {
                return;
            }
            clearTimeout(timer);
            timer = setTimeout(() => LLMPromptEnhancerUI.remember('llmpe_preview_height', preview.offsetHeight), 300);
        }).observe(preview);
    }

    /** Saves the instruction editor. */
    saveEditor() {
        let error = getRequiredElementById('llmpe_edit_error');
        error.textContent = 'saving...';
        genericRequest('LLMPromptEnhancerSaveInstruction', { text: getRequiredElementById('llmpe_edit_text').value, kind: this.editKind || this.currentKind() }, () => {
            $('#llmpe_edit_modal').modal('hide');
            this.loadInstructionPreview();
        }, 0, e => {
            error.textContent = e;
        });
    }

    /** Adds an 'Add' button under the parameter group's instruction field: appends its text to instruction.txt. */
    addInstructionButton() {
        let field = document.getElementById('input_llmenhanceinstruction');
        if (!field || document.getElementById('llmpe_add_instruction')) {
            return;
        }
        let box = findParentOfClass(field, 'auto-input');
        let row = createDiv(null, 'llmpe-add-row');
        row.innerHTML = `<button class="basic-button" id="llmpe_add_instruction" title="Append this text to the main instruction the current models use (Flux2 Klein, or MiniMax H3 when the video model is H3)">Add</button><span class="llmpe-hint" id="llmpe_add_state"></span>`;
        box.after(row);
        getRequiredElementById('llmpe_add_instruction').addEventListener('click', () => {
            let state = getRequiredElementById('llmpe_add_state');
            if (field.value.trim() == '') {
                state.textContent = ' nothing to add';
                return;
            }
            // The instruction the current models use, as a generation would pick it - not whatever the tab's dropdown was switched to.
            let input = this.pageInput() || {};
            genericRequest('LLMPromptEnhancerKind', { model: input.model || '', videomodel: input.videomodel || '' }, kindData => {
                genericRequest('LLMPromptEnhancerAddInstruction', { text: field.value, kind: kindData.kind }, () => {
                    state.textContent = ` added to the ${kindData.kinds[kindData.kind]} instruction`;
                    this.refreshKind();
                }, 0, e => {
                    state.textContent = ` ${e}`;
                });
            }, 0, e => {
                state.textContent = ` ${e}`;
            });
        });
    }

    // ---------------------------------------------------------------- Try it

    /** The temperature in use: the parameter's value (0.7 when the parameter isn't there). */
    currentTemp() {
        let elem = this.tempInput();
        let value = elem ? parseFloat(elem.value) : NaN;
        return isNaN(value) ? 0.7 : value;
    }

    /** Runs Try it: one request per expansion, each result shown as it comes. */
    tryIt() {
        if (this.trying) {
            this.stopTry = true;
            getRequiredElementById('llmpe_try_state').textContent = 'stopping after this one...';
            return;
        }
        let prompt = getRequiredElementById('llmpe_try_prompt').value;
        let out = getRequiredElementById('llmpe_try_out');
        let state = getRequiredElementById('llmpe_try_state');
        if (prompt.trim() == '') {
            state.textContent = 'Type a prompt first.';
            return;
        }
        let count = Math.max(3, Math.min(20, parseInt(getRequiredElementById('llmpe_try_count').value) || 3));
        getRequiredElementById('llmpe_try_count').value = count;
        let seed = parseInt(getRequiredElementById('llmpe_try_seed').value);
        if (isNaN(seed)) {
            seed = -1;
        }
        let instrElem = document.getElementById('input_llmenhanceinstruction');
        let toggle = this.groupToggle();
        let instruction = instrElem && toggle && toggle.checked ? instrElem.value : '';
        let temperature = this.currentTemp();
        out.innerHTML = '';
        this.trying = true;
        this.stopTry = false;
        let button = getRequiredElementById('llmpe_try_run');
        button.textContent = 'Stop';
        let done = 0;
        let finish = (text) => {
            this.trying = false;
            button.textContent = 'Enhance';
            state.textContent = text;
        };
        let next = () => {
            if (done >= count || this.stopTry) {
                finish(`${done} of ${count} done (temperature ${temperature})`);
                return;
            }
            state.textContent = `expansion ${done + 1} of ${count} (temperature ${temperature})...`;
            let started = Date.now();
            // The page's parameters go along, so Try picks the same instruction and start picture as a generation would.
            let genInput = this.pageInput();
            genericRequest('LLMPromptEnhancerTry', { prompt: prompt, count: 1, wildcard_seed: seed, temperature: temperature, instruction: instruction, gen_input: genInput ? JSON.stringify(genInput) : '' }, data => {
                if (data.error) {
                    finish(data.error);
                    return;
                }
                let r = data.results[0];
                let block = createDiv(null, 'llmpe-try-result');
                let kindText = r.kind ? ` &middot; ${escapeHtml(r.kind)}${r.h3 ? ` (${escapeHtml(r.h3)})` : ''}` : '';
                let html = `<div class="llmpe-try-head">#${done + 1} &middot; wildcard seed ${r.seed}${kindText} &middot; ${((Date.now() - started) / 1000).toFixed(1)} s</div>`;
                html += `<div class="llmpe-try-part"><b>Interpreted Prompt</b> (yours)</div><div class="llmpe-try-text">${escapeHtmlNoBr(r.interpreted || '')}</div>`;
                if (r.error) {
                    html += `<div class="llmpe-try-error">${escapeHtmlNoBr(r.error)}</div>`;
                }
                else {
                    html += `<div class="llmpe-try-part"><b>Enhanced Prompt</b> (the LLM's)</div><div class="llmpe-try-text llmpe-try-llm">${escapeHtmlNoBr(r.enhanced || '')}</div>`;
                    if (r.note) {
                        html += `<div class="llmpe-hint">${escapeHtmlNoBr(r.note)}</div>`;
                    }
                }
                block.innerHTML = html;
                out.appendChild(block);
                done++;
                if (r.error) {
                    finish(`stopped: ${r.error}`);
                    return;
                }
                next();
            }, 0, e => {
                finish(e);
            });
        };
        next();
    }

    // ---------------------------------------------------------------- bottom bar

    /** Adds 'LLM: [0.9]' after the model dropdown in the bottom bar. */
    addBarDropdown() {
        if (document.getElementById('llmpe_bar_temp')) {
            return;
        }
        let model = document.getElementById('current_model');
        if (!model) {
            return;
        }
        let span = document.createElement('span');
        span.className = 'bottom-info-bar-component';
        span.id = 'llmpe_bar_wrapper';
        span.style.display = 'none';
        span.innerHTML = `<b>LLM</b>: <select class="auto-dropdown current_model_view" id="llmpe_bar_temp" title="LLM Prompt Enhancer temperature - Off switches the enhancer off"></select>`;
        model.parentElement.after(span);
        getRequiredElementById('llmpe_bar_temp').addEventListener('change', () => this.barChanged());
    }

    /** Asks the server for the temperature range (model family or Setup), then redraws the dropdown. */
    loadRange() {
        genericRequest('LLMPromptEnhancerTempRange', {}, data => {
            this.range = data;
            this.updateBar();
        }, 0, e => {
            this.updateBar();
        });
    }

    /** Redraws the bottom bar dropdown from the parameter group's state. */
    updateBar() {
        let wrapper = document.getElementById('llmpe_bar_wrapper');
        let select = document.getElementById('llmpe_bar_temp');
        if (!wrapper || !select || !this.settings) {
            return;
        }
        let toggle = this.groupToggle();
        let tempElem = this.tempInput();
        if (!this.settings.temp_in_bar || !toggle || !tempElem) {
            wrapper.style.display = 'none';
            return;
        }
        wrapper.style.display = '';
        let values = [];
        let low = Math.round(this.range.low * 10), high = Math.round(this.range.high * 10);
        for (let v = low; v <= high; v++) {
            values.push((v / 10).toFixed(1));
        }
        let current = parseFloat(tempElem.value);
        let currentText = isNaN(current) ? null : `${Math.round(current * 100) / 100}`;
        if (currentText != null && !values.some(v => parseFloat(v) == current)) {
            values.push(currentText);
            values.sort((a, b) => parseFloat(a) - parseFloat(b));
        }
        let html = `<option value="off">Off</option>`;
        for (let v of values) {
            html += `<option value="${v}">${v}</option>`;
        }
        select.innerHTML = html;
        select.title = `LLM Prompt Enhancer temperature${this.range.family ? ` (range for ${this.range.family} models)` : ''} - Off switches the enhancer off`;
        if (!toggle.checked || currentText == null) {
            select.value = 'off';
        }
        else {
            select.value = values.find(v => parseFloat(v) == current);
        }
        autoSelectWidth(select);
    }

    /** The bottom bar dropdown changed: Off switches the group off, a value switches it on with that temperature. */
    barChanged() {
        let select = getRequiredElementById('llmpe_bar_temp');
        let toggle = this.groupToggle();
        let tempElem = this.tempInput();
        if (!toggle || !tempElem) {
            return;
        }
        let on = select.value != 'off';
        if (on) {
            tempElem.value = select.value;
            triggerChangeFor(tempElem);
        }
        if (toggle.checked != on) {
            toggle.checked = on;
            doToggleGroup('input_group_content_llmpromptenhancer');
            triggerChangeFor(toggle);
        }
        autoSelectWidth(select);
    }

    /** After the parameters are built: the Add button, and keep the bottom bar in step with the group. */
    afterParamsBuilt() {
        this.addInstructionButton();
        let toggle = this.groupToggle();
        let tempElem = this.tempInput();
        let slider = document.getElementById('input_llmenhancecreativity_rangeslider');
        for (let elem of [toggle, tempElem, slider]) {
            if (elem && !elem.dataset.llmpeHooked) {
                elem.dataset.llmpeHooked = 'yes';
                elem.addEventListener('change', () => setTimeout(() => this.updateBar(), 0));
            }
        }
        this.updateBar();
    }
}

/** Image info: 'Original Prompt' / 'Interpreted Prompt' (after wildcards, what the model got) / 'Enhanced Prompt' (what the model made of it).
 * Display only - wraps Swarm's formatter; renders without the enhancer look as before. */
function llmpeWrapMetadataFormatter() {
    if (typeof getFormattedMetadataEntries != 'function' || getFormattedMetadataEntries.llmpeWrapped) {
        return;
    }
    let original = getFormattedMetadataEntries;
    let wrapped = function (metadata) {
        let result = original(metadata);
        try {
            if (!metadata || !result || !result.entries) {
                return result;
            }
            let data = JSON.parse(interpretMetadata(metadata));
            let extra = data.sui_extra_data || {};
            let enhanced = (data.sui_image_params || {}).prompt;
            let before = extra.llm_prompt_before_enhance;
            let once = extra.llm_enhanced_prompt;
            if (!before && !once) {
                return result;
            }
            let entries = result.entries;
            let promptKeys = ['Original Prompt', 'Interpreted Prompt', 'prompt'];
            let interpretedIndex = entries.findIndex(e => e.key == 'Interpreted Prompt');
            if (interpretedIndex < 0) {
                return result;
            }
            let enhancedEntry = entries[interpretedIndex];
            if (enhancedEntry.compareValue != enhanced) {
                return result;
            }
            enhancedEntry.key = 'Enhanced Prompt';
            // the extra-data line that repeats a prompt goes (the prompt lines show it)
            let duplicate = entries.findIndex(e => !promptKeys.includes(e.key) && e.key != 'Enhanced Prompt' && e.compareValue === (before || once));
            let moved = null;
            if (duplicate >= 0) {
                moved = entries.splice(duplicate, 1)[0];
            }
            let originalEntry = entries.find(e => e.key == 'Original Prompt');
            if (before && moved && (!originalEntry || originalEntry.compareValue != before)) {
                moved.key = 'Interpreted Prompt';
                moved.id = 'Interpreted Prompt';
                moved.keyTitle = 'The prompt after the wildcards were filled in - what the LLM got.';
                moved.breakAfter = true;
                interpretedIndex = entries.indexOf(enhancedEntry);
                let onTop = getUserSetting('ui.interpretedpromptontop', false);
                entries.splice(onTop ? interpretedIndex + 1 : interpretedIndex, 0, moved);
            }
        }
        catch (e) {
            console.log(`LLM Prompt Enhancer: image info: ${e}`);
        }
        return result;
    };
    wrapped.llmpeWrapped = true;
    getFormattedMetadataEntries = wrapped;
}

let llmPromptEnhancer = new LLMPromptEnhancerUI();
llmPromptEnhancer.injectTab();
llmPromptEnhancer.addBarDropdown();
llmpeWrapMetadataFormatter();
postParamBuildSteps.push(() => {
    llmPromptEnhancer.afterParamsBuilt();
    // The models are known now: the tab's instruction dropdown follows them.
    llmPromptEnhancer.refreshKind();
});
sessionReadyCallbacks.push(() => {
    llmPromptEnhancer.loadSettings();
    llmPromptEnhancer.loadInstructionPreview();
});
